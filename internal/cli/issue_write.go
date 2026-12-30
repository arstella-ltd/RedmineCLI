package cli

import (
	"context"
	"errors"
	"fmt"
	"io"
	"os"
	"slices"
	"strings"

	"github.com/spf13/cobra"

	"github.com/arstella-ltd/RedmineCLI/internal/output"
	"github.com/arstella-ltd/RedmineCLI/internal/redmine"
)

// readDescription は --description と --description-file のどちらかの値を返す。
// 指定がなければ nil を返す。
func (a *App) readDescription(cmd *cobra.Command, text, file string) (*string, error) {
	if cmd.Flags().Changed("description") {
		return &text, nil
	}
	if file == "" {
		return nil, nil
	}
	var data []byte
	var err error
	if file == "-" {
		data, err = io.ReadAll(a.In)
	} else {
		data, err = os.ReadFile(file)
	}
	if err != nil {
		return nil, fmt.Errorf("cannot read the description: %w", err)
	}
	s := strings.TrimPrefix(string(data), "\ufeff")
	return &s, nil
}

func (a *App) issueCreateCommand() *cobra.Command {
	var project, subject, description, file, tracker, priority, assignee, version string
	var asJSON bool
	cmd := &cobra.Command{
		Use:     "create",
		Short:   "Create an issue",
		Example: `  redmine issue create -p my-project -t "Fix login" -a @me`,
		Args:    cobra.NoArgs,
		RunE: func(cmd *cobra.Command, _ []string) error {
			ctx := cmd.Context()
			c, err := a.connect()
			if err != nil {
				return err
			}
			if project == "" {
				project = c.session.Profile.DefaultProject
			}
			if project == "" && a.Interactive {
				if project, err = a.prompt("Project (identifier, name, or ID)"); err != nil {
					return err
				}
			}
			if project == "" {
				return errors.New("--project is required")
			}
			if subject == "" && a.Interactive {
				if subject, err = a.prompt("Subject"); err != nil {
					return err
				}
			}
			if strings.TrimSpace(subject) == "" {
				return errors.New("--subject is required")
			}

			in := redmine.IssueInput{Subject: &subject}
			if in.Description, err = a.readDescription(cmd, description, file); err != nil {
				return err
			}
			projectID, err := c.projectID(ctx, project)
			if err != nil {
				return err
			}
			in.ProjectID = &projectID
			if tracker != "" {
				id, err := c.trackerID(ctx, tracker)
				if err != nil {
					return err
				}
				in.TrackerID = &id
			}
			if priority != "" {
				id, err := c.priorityID(ctx, priority)
				if err != nil {
					return err
				}
				in.PriorityID = &id
			}
			if assignee != "" {
				id, err := c.userID(ctx, assignee)
				if err != nil {
					return err
				}
				in.AssignedToID = redmine.RefTo(id)
			}
			if version != "" {
				id, err := c.versionID(ctx, version, func() (int, error) { return projectID, nil })
				if err != nil {
					return err
				}
				in.FixedVersionID = redmine.RefTo(id)
			}

			issue, err := c.CreateIssue(ctx, in)
			if err != nil {
				return err
			}
			if asJSON {
				return output.JSON(a.Out, issue)
			}
			a.printf("Created issue #%d: %s\n%s\n", issue.ID, output.Line(issue.Subject), c.issueURL(issue.ID))
			return nil
		},
	}
	f := cmd.Flags()
	f.StringVarP(&project, "project", "p", "", "Project (identifier, name, or ID; default: default_project setting)")
	f.StringVarP(&subject, "subject", "t", "", "Issue subject")
	f.StringVarP(&description, "description", "d", "", "Issue description")
	f.StringVarP(&file, "description-file", "D", "", "Read the description from a file (- for stdin)")
	f.StringVar(&tracker, "tracker", "", "Tracker (name or ID)")
	f.StringVar(&priority, "priority", "", "Priority (name or ID)")
	f.StringVarP(&assignee, "assignee", "a", "", "Assignee (login, name, ID, or @me)")
	f.StringVar(&version, "version", "", "Target version (name or ID)")
	f.BoolVar(&asJSON, "json", false, "Output the created issue in JSON format")
	cmd.MarkFlagsMutuallyExclusive("description", "description-file")
	renameFlags(cmd, map[string]string{"title": "subject"})
	return cmd
}

func (a *App) issueEditCommand() *cobra.Command {
	var subject, description, file, status, priority, assignee, version, notes string
	var doneRatio int
	var asJSON bool
	cmd := &cobra.Command{
		Use:   "edit <id>",
		Short: "Edit an issue",
		Long:  "Edit an issue. Only the given fields are changed.",
		Example: `  redmine issue edit 123 --status Resolved --done-ratio 100
  redmine issue edit 123 --assignee=    # remove the assignee`,
		Args: cobra.ExactArgs(1),
		RunE: func(cmd *cobra.Command, args []string) error {
			ctx := cmd.Context()
			id, err := parseID("issue", args[0])
			if err != nil {
				return err
			}
			given := cmd.Flags().Changed
			var in redmine.IssueInput
			if given("subject") {
				if strings.TrimSpace(subject) == "" {
					return errors.New("--subject cannot be empty")
				}
				in.Subject = &subject
			}
			if given("done-ratio") {
				if err := validateDoneRatio(doneRatio); err != nil {
					return err
				}
				in.DoneRatio = &doneRatio
			}
			if given("notes") {
				in.Notes = &notes
			}
			if given("status") && status == "" || given("priority") && priority == "" {
				return errors.New("--status and --priority cannot be empty")
			}
			if in.Description, err = a.readDescription(cmd, description, file); err != nil {
				return err
			}
			if in.Empty() && !given("status") && !given("priority") && !given("assignee") && !given("version") {
				return errors.New("no changes specified. Run 'redmine issue edit --help' for the available options")
			}

			c, err := a.connect()
			if err != nil {
				return err
			}
			if given("status") {
				statusID, err := c.statusID(ctx, status)
				if err != nil {
					return err
				}
				in.StatusID = &statusID
			}
			if given("priority") {
				priorityID, err := c.priorityID(ctx, priority)
				if err != nil {
					return err
				}
				in.PriorityID = &priorityID
			}
			if given("assignee") {
				in.AssignedToID, err = refTo(assignee, func() (int, error) { return c.userID(ctx, assignee) })
				if err != nil {
					return err
				}
			}
			if given("version") {
				in.FixedVersionID, err = refTo(version, func() (int, error) {
					return c.versionID(ctx, version, func() (int, error) { return c.projectOf(ctx, id) })
				})
				if err != nil {
					return err
				}
			}
			if in.StatusID != nil {
				_, err = c.updateStatus(ctx, id, in)
			} else {
				err = c.UpdateIssue(ctx, id, in)
			}
			if err != nil {
				return err
			}
			if asJSON {
				issue, err := c.Issue(ctx, id)
				if err != nil {
					return fmt.Errorf("issue #%d was updated, but it cannot be read: %w", id, err)
				}
				return output.JSON(a.Out, issue)
			}
			a.printf("Updated issue #%d\n%s\n", id, c.issueURL(id))
			return nil
		},
	}
	f := cmd.Flags()
	f.StringVarP(&subject, "subject", "t", "", "New subject")
	f.StringVarP(&description, "description", "d", "", "New description (empty to clear)")
	f.StringVarP(&file, "description-file", "D", "", "Read the description from a file (- for stdin)")
	f.StringVarP(&status, "status", "s", "", "New status (name or ID)")
	f.StringVar(&priority, "priority", "", "New priority (name or ID)")
	f.StringVarP(&assignee, "assignee", "a", "", "New assignee (login, name, ID, or @me; --assignee= to remove)")
	f.IntVar(&doneRatio, "done-ratio", 0, "Progress percentage (0-100)")
	f.StringVar(&version, "version", "", "New target version (name or ID; --version= to remove)")
	f.StringVar(&notes, "notes", "", "Add a comment with the change")
	f.BoolVar(&asJSON, "json", false, "Output the updated issue in JSON format")
	cmd.MarkFlagsMutuallyExclusive("description", "description-file")
	renameFlags(cmd, map[string]string{"title": "subject", "add-assignee": "assignee"})
	return cmd
}

// refTo は空文字列を「参照を外す」、それ以外を ID への参照に変える。
func refTo(value string, resolve func() (int, error)) (*redmine.Ref, error) {
	if value == "" {
		return redmine.ClearRef(), nil
	}
	id, err := resolve()
	if err != nil {
		return nil, err
	}
	return redmine.RefTo(id), nil
}

func (c *conn) projectOf(ctx context.Context, issueID int) (int, error) {
	issue, err := c.Issue(ctx, issueID)
	if err != nil {
		return 0, err
	}
	if issue.Project == nil {
		return 0, fmt.Errorf("issue #%d has no project", issueID)
	}
	return issue.Project.ID, nil
}

func validateDoneRatio(n int) error {
	if n < 0 || n > 100 {
		return errors.New("--done-ratio must be between 0 and 100")
	}
	return nil
}

func (a *App) issueCommentCommand() *cobra.Command {
	var message string
	cmd := &cobra.Command{
		Use:     "comment <id>",
		Short:   "Add a comment to an issue",
		Example: `  redmine issue comment 123 -m "Fixed in v1.2"`,
		Args:    cobra.ExactArgs(1),
		RunE: func(cmd *cobra.Command, args []string) error {
			id, err := parseID("issue", args[0])
			if err != nil {
				return err
			}
			if strings.TrimSpace(message) == "" {
				return errors.New("--message is required")
			}
			c, err := a.connect()
			if err != nil {
				return err
			}
			if err := c.UpdateIssue(cmd.Context(), id, redmine.IssueInput{Notes: &message}); err != nil {
				return err
			}
			a.printf("Added a comment to issue #%d\n%s\n", id, c.issueURL(id))
			return nil
		},
	}
	cmd.Flags().StringVarP(&message, "message", "m", "", "Comment text")
	return cmd
}

// closeResult は issue close --json の出力。Closed には、すでに終了していて
// 変更しなかったチケットも含める。
type closeResult struct {
	Closed []closedIssue `json:"closed"`
	Errors []closeError  `json:"errors"`
}

type closedIssue struct {
	ID        int     `json:"id"`
	Subject   string  `json:"subject"`
	Status    *string `json:"status"`
	DoneRatio int     `json:"done_ratio"`
}

type closeError struct {
	ID    int    `json:"id"`
	Error string `json:"error"`
}

func newClosedIssue(issue *redmine.Issue) closedIssue {
	out := closedIssue{ID: issue.ID, Subject: issue.Subject, DoneRatio: issue.DoneRatio}
	if issue.Status != nil {
		out.Status = &issue.Status.Name
	}
	return out
}

func (a *App) issueCloseCommand() *cobra.Command {
	var comment, status string
	var doneRatio int
	var asJSON bool
	cmd := &cobra.Command{
		Use:     "close <id>...",
		Short:   "Close one or more issues",
		Example: `  redmine issue close 123 124 -m "Released"`,
		Args:    cobra.MinimumNArgs(1),
		RunE: func(cmd *cobra.Command, args []string) error {
			ctx := cmd.Context()
			ids := make([]int, len(args))
			for i, arg := range args {
				id, err := parseID("issue", arg)
				if err != nil {
					return err
				}
				ids[i] = id
			}
			if err := validateDoneRatio(doneRatio); err != nil {
				return err
			}
			c, err := a.connect()
			if err != nil {
				return err
			}
			statusID, closed, err := c.closingStatus(ctx, status)
			if err != nil {
				return err
			}
			in := redmine.IssueInput{StatusID: &statusID, DoneRatio: &doneRatio}
			if comment != "" {
				in.Notes = &comment
			}

			// 1 件が失敗しても残りを処理し、最後にまとめて失敗を返す。
			result := closeResult{Closed: []closedIssue{}, Errors: []closeError{}}
			for _, id := range ids {
				issue, already, err := c.closeIssue(ctx, id, closed, in)
				if err != nil {
					text := a.errorText(err)
					result.Errors = append(result.Errors, closeError{id, text})
					fmt.Fprintf(a.Err, "Error: cannot close issue #%d: %s\n", id, text)
					continue
				}
				result.Closed = append(result.Closed, newClosedIssue(issue))
				if already {
					fmt.Fprintf(a.Err, "Issue #%d is already closed and was not changed\n", id)
				} else if !asJSON {
					a.printf("Closed issue #%d\n%s\n", id, c.issueURL(id))
				}
			}
			if asJSON {
				if err := output.JSON(a.Out, result); err != nil {
					return err
				}
			}
			if len(result.Errors) > 0 {
				return exitError(1)
			}
			return nil
		},
	}
	f := cmd.Flags()
	f.StringVarP(&comment, "comment", "m", "", "Add a comment when closing")
	f.StringVarP(&status, "status", "s", "", "Closed status to use (name or ID; default: the first closed status)")
	f.IntVar(&doneRatio, "done-ratio", 100, "Progress percentage (0-100)")
	f.BoolVar(&asJSON, "json", false, "Output the results in JSON format")
	renameFlags(cmd, map[string]string{"message": "comment"})
	return cmd
}

// closingStatus は使用する終了ステータスの ID と、全終了ステータスの ID を返す。
func (c *conn) closingStatus(ctx context.Context, value string) (int, []int, error) {
	statuses, err := c.Statuses(ctx)
	if err != nil {
		return 0, nil, err
	}
	var ids []int
	var names []string
	selected := 0
	wanted, _ := numericID(value)
	for _, s := range statuses {
		if !s.Closed() {
			continue
		}
		ids, names = append(ids, s.ID), append(names, s.Name)
		if selected == 0 && (value == "" || wanted == s.ID || strings.EqualFold(s.Name, value)) {
			selected = s.ID
		}
	}
	if len(ids) == 0 {
		return 0, nil, errors.New("no closed status is defined in Redmine")
	}
	if selected == 0 {
		return 0, nil, fmt.Errorf("%q is not a closed status. Available: %s", value, strings.Join(names, ", "))
	}
	return selected, ids, nil
}

// closeIssue はチケットを終了し、終了後の内容を返す。すでに終了している
// チケットは、別の終了ステータスに変えないよう何もせず already を true にする。
func (c *conn) closeIssue(ctx context.Context, id int, closed []int, in redmine.IssueInput) (issue *redmine.Issue, already bool, err error) {
	issue, err = c.Issue(ctx, id)
	if err != nil {
		return nil, false, err
	}
	if issue.Status != nil && slices.Contains(closed, issue.Status.ID) {
		return issue, true, nil
	}
	issue, err = c.updateStatus(ctx, id, in)
	return issue, false, err
}

// updateStatus は更新後の状態を読み直して返す。ワークフローで許可されないステータスの
// 変更を、Redmine は成功応答のまま無視するため。
func (c *conn) updateStatus(ctx context.Context, id int, in redmine.IssueInput) (*redmine.Issue, error) {
	if err := c.UpdateIssue(ctx, id, in); err != nil {
		return nil, err
	}
	issue, err := c.Issue(ctx, id)
	if err != nil {
		return nil, fmt.Errorf("the update was sent, but the result cannot be read: %w", err)
	}
	if issue.Status == nil || issue.Status.ID != *in.StatusID {
		return nil, fmt.Errorf("the status is still %q. The workflow may not allow this change; other fields may have been updated", statusName(issue.Status))
	}
	return issue, nil
}
