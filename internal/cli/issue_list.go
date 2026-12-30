package cli

import (
	"context"
	"errors"
	"fmt"
	"slices"
	"strconv"
	"strings"

	"github.com/spf13/cobra"

	"github.com/arstella-ltd/RedmineCLI/internal/config"
	"github.com/arstella-ltd/RedmineCLI/internal/output"
	"github.com/arstella-ltd/RedmineCLI/internal/redmine"
)

func (a *App) issueCommand() *cobra.Command {
	return group("issue", "Manage issues",
		a.issueListCommand(), a.issueViewCommand(), a.issueCreateCommand(), a.issueEditCommand(),
		a.issueCommentCommand(), a.issueCloseCommand(), a.issueAttachmentCommand())
}

type listOptions struct {
	assignee, status, project, priority, author, version, search, sort string

	limit, offset           int
	json, web, absoluteTime bool
}

func (a *App) issueListCommand() *cobra.Command {
	var o listOptions
	cmd := &cobra.Command{
		Use:     "list",
		Aliases: []string{"ls"},
		Short:   "List issues",
		Example: `  redmine issue list -a @me
  redmine issue list -p my-project -s all --sort updated_on:desc
  redmine issue list -q "login error" --json`,
		Args: cobra.NoArgs,
		RunE: func(cmd *cobra.Command, _ []string) error {
			return a.listIssues(cmd.Context(), o)
		},
	}
	f := cmd.Flags()
	f.StringVarP(&o.assignee, "assignee", "a", "", "Filter by assignee (login, name, ID, or @me)")
	f.StringVarP(&o.status, "status", "s", "", "Filter by status (open, closed, all, name, or ID; default: open, or all with --search)")
	f.StringVarP(&o.project, "project", "p", "", "Filter by project (identifier, name, or ID)")
	f.StringVar(&o.priority, "priority", "", "Filter by priority (name or ID)")
	f.StringVar(&o.author, "author", "", "Filter by author (login, name, ID, or @me)")
	f.StringVar(&o.version, "version", "", "Filter by target version (name with --project, or ID)")
	f.StringVarP(&o.search, "search", "q", "", "Search in issue titles, descriptions, and comments")
	f.StringVar(&o.sort, "sort", "", "Sort by field[:asc|desc], comma separated (e.g. priority:desc,id)")
	f.IntVarP(&o.limit, "limit", "L", 0, "Maximum number of issues (default: page_size setting, 30)")
	f.IntVar(&o.offset, "offset", 0, "Number of issues to skip")
	f.BoolVar(&o.json, "json", false, "Output in JSON format")
	f.BoolVarP(&o.web, "web", "w", false, "Open the list in the web browser")
	f.BoolVar(&o.absoluteTime, "absolute-time", false, "Show absolute time instead of relative time")
	renameFlags(cmd, map[string]string{"target-version": "version"})
	return cmd
}

func (a *App) listIssues(ctx context.Context, o listOptions) error {
	if o.limit < 0 || o.offset < 0 {
		return errors.New("--limit and --offset cannot be negative")
	}
	if err := validateSort(o.sort); err != nil {
		return err
	}
	c, err := a.connect()
	if err != nil {
		return err
	}
	filter, err := c.issueFilter(ctx, o)
	if err != nil {
		return err
	}
	if o.web {
		return a.browse(webListURL(c.session.Profile.URL, o.search, filter))
	}

	var issues []redmine.Issue
	if o.search != "" {
		var truncated bool
		issues, truncated, err = c.SearchIssues(ctx, o.search, filter)
		if truncated {
			fmt.Fprintln(a.Err, "Warning: the search matched too many issues. Only the first 500 matches were filtered; use a more specific search")
		}
	} else {
		issues, err = c.Issues(ctx, filter)
	}
	if err != nil {
		return err
	}
	if o.json || c.cfg.OutputFormat == config.OutputJSON {
		return output.JSON(a.Out, issues)
	}
	if len(issues) == 0 {
		fmt.Fprintln(a.Err, "No issues found")
		return nil
	}
	format := c.timeFormat(o.absoluteTime)
	t := output.Table{Header: []string{"ID", "SUBJECT", "PRIORITY", "STATUS", "ASSIGNEE", "PROJECT", "DUE DATE", "UPDATED"}}
	for _, i := range issues {
		t.Rows = append(t.Rows, []string{
			strconv.Itoa(i.ID), i.Subject, nameOf(i.Priority), statusName(i.Status), nameOf(i.AssignedTo),
			nameOf(i.Project), i.DueDate.Get(), output.Time(i.UpdatedOn, a.Now(), format),
		})
	}
	return t.Render(a.Out, a.Width)
}

func (c *conn) issueFilter(ctx context.Context, o listOptions) (redmine.IssueFilter, error) {
	f := redmine.IssueFilter{Sort: o.sort, Offset: o.offset, Limit: o.limit}
	if f.Limit == 0 {
		f.Limit = c.cfg.PageSize
	}
	// Redmine の一覧の条件は、本人を表す "me" を受け付ける。
	person := func(value string) (string, error) {
		if value == "@me" {
			return "me", nil
		}
		return resolved(value, func() (int, error) { return c.userID(ctx, value) })
	}
	var err error
	if f.AssignedToID, err = person(o.assignee); err != nil {
		return f, err
	}
	if f.AuthorID, err = person(o.author); err != nil {
		return f, err
	}
	if f.ProjectID, err = resolved(o.project, func() (int, error) { return c.projectID(ctx, o.project) }); err != nil {
		return f, err
	}
	if f.PriorityID, err = resolved(o.priority, func() (int, error) { return c.priorityID(ctx, o.priority) }); err != nil {
		return f, err
	}
	f.VersionID, err = resolved(o.version, func() (int, error) {
		return c.versionID(ctx, o.version, func() (int, error) {
			if f.ProjectID == "" {
				return 0, errors.New("--project is required to use a version name")
			}
			return strconv.Atoi(f.ProjectID)
		})
	})
	if err != nil {
		return f, err
	}
	switch status := strings.ToLower(o.status); {
	case status == "all", status == "" && o.search != "":
		f.StatusID = "*"
	case status == "":
		f.StatusID = "open"
	case status == "open", status == "closed":
		f.StatusID = status
	default:
		f.StatusID, err = resolved(o.status, func() (int, error) { return c.statusID(ctx, o.status) })
	}
	return f, err
}

// resolved は指定がある条件だけを ID に変える。
func resolved(value string, resolve func() (int, error)) (string, error) {
	if value == "" {
		return "", nil
	}
	id, err := resolve()
	return strconv.Itoa(id), err
}

var sortFields = []string{
	"id", "project", "tracker", "status", "priority", "subject", "author", "assigned_to", "updated_on",
	"category", "fixed_version", "start_date", "due_date", "estimated_hours", "done_ratio", "created_on", "closed_on",
}

// validateSort は、Redmine が黙って無視する誤った並べ替え指定をエラーにする。
func validateSort(sort string) error {
	if sort == "" {
		return nil
	}
	for _, part := range strings.Split(sort, ",") {
		field, direction, hasDirection := strings.Cut(part, ":")
		if !slices.Contains(sortFields, field) && !strings.HasPrefix(field, "cf_") {
			return fmt.Errorf("invalid sort field %q. Valid fields: %s", field, strings.Join(sortFields, ", "))
		}
		if hasDirection && direction != "asc" && direction != "desc" {
			return fmt.Errorf("invalid sort direction %q (use asc or desc)", direction)
		}
	}
	return nil
}

func webListURL(base, search string, f redmine.IssueFilter) string {
	q := f.Values()
	switch f.StatusID {
	case "open":
		q.Set("status_id", "o")
	case "closed":
		q.Set("status_id", "c")
	}
	q.Set("set_filter", "1")
	if search != "" {
		// 一覧画面は検索語を条件にできないため、検索画面を開く。
		q = map[string][]string{"q": {search}, "issues": {"1"}}
		if f.StatusID == "open" {
			q.Set("open_issues", "1")
		}
		return base + "/search?" + q.Encode()
	}
	return base + "/issues?" + q.Encode()
}

func (c *conn) timeFormat(absolute bool) config.TimeFormat {
	if absolute {
		return config.TimeAbsolute
	}
	return c.cfg.TimeFormat
}

func nameOf(n *redmine.Named) string {
	if n == nil {
		return "-"
	}
	return n.Name
}

func statusName(s *redmine.Status) string {
	if s == nil {
		return "-"
	}
	return s.Name
}
