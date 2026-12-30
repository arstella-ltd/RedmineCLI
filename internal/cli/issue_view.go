package cli

import (
	"context"
	"fmt"
	"regexp"
	"strings"

	"github.com/spf13/cobra"

	"github.com/arstella-ltd/RedmineCLI/internal/config"
	"github.com/arstella-ltd/RedmineCLI/internal/output"
	"github.com/arstella-ltd/RedmineCLI/internal/redmine"
	"github.com/arstella-ltd/RedmineCLI/internal/sixel"
)

const (
	imageWidth     = 200
	thumbnailWidth = 100
)

// imageRef は Markdown の ![alt](file) と、Redmine の {{thumbnail(file)}}、
// {{image(file)}}、Textile の !file! に一致する。
var imageRef = regexp.MustCompile(`!\[[^\]]*\]\(([^)\s]+)[^)]*\)|\{\{\s*(thumbnail|image)\s*\(([^,)]+)[^)]*\)\s*\}\}|!([^\s!]+\.[A-Za-z]{3,4})!`)

type viewOptions struct{ json, web, comments, image, absoluteTime bool }

func (a *App) issueViewCommand() *cobra.Command {
	var o viewOptions
	cmd := &cobra.Command{
		Use:   "view <id>",
		Short: "View an issue",
		Args:  cobra.ExactArgs(1),
		RunE: func(cmd *cobra.Command, args []string) error {
			id, err := parseID("issue", args[0])
			if err != nil {
				return err
			}
			if o.web {
				base, err := a.baseURL()
				if err != nil {
					return err
				}
				return a.browse(fmt.Sprintf("%s/issues/%d", base, id))
			}
			c, err := a.connect()
			if err != nil {
				return err
			}
			issue, err := c.Issue(cmd.Context(), id)
			if err != nil {
				return err
			}
			if o.json || c.cfg.OutputFormat == config.OutputJSON && !o.image {
				return output.JSON(a.Out, issue)
			}
			return a.printIssue(cmd.Context(), c, issue, o)
		},
	}
	f := cmd.Flags()
	f.BoolVarP(&o.comments, "comments", "c", false, "Show all comments and changes (default: only the latest comment)")
	f.BoolVar(&o.json, "json", false, "Output in JSON format")
	f.BoolVarP(&o.web, "web", "w", false, "Open the issue in the web browser")
	f.BoolVar(&o.image, "image", false, "Show attached images inline with Sixel graphics")
	f.BoolVar(&o.absoluteTime, "absolute-time", false, "Show absolute time instead of relative time")
	return cmd
}

func (a *App) printIssue(ctx context.Context, c *conn, i *redmine.Issue, o viewOptions) error {
	format := c.timeFormat(o.absoluteTime)
	due := i.DueDate.Get()
	if due == "" {
		due = "-"
	}
	a.printf("#%d %s\n\n", i.ID, output.Line(i.Subject))
	for _, row := range [][2]string{
		{"Project", nameOf(i.Project)},
		{"Tracker", nameOf(i.Tracker)},
		{"Status", statusName(i.Status)},
		{"Priority", nameOf(i.Priority)},
		{"Author", nameOf(i.Author)},
		{"Assignee", nameOf(i.AssignedTo)},
		{"Version", nameOf(i.FixedVersion)},
		{"Progress", fmt.Sprintf("%d%%", i.DoneRatio)},
		{"Due date", due},
		{"Created", output.Time(i.CreatedOn, a.Now(), format)},
		{"Updated", output.Time(i.UpdatedOn, a.Now(), format)},
		{"URL", c.issueURL(i.ID)},
	} {
		a.printf("%-9s %s\n", row[0]+":", output.Line(row[1]))
	}
	if strings.TrimSpace(i.Description) != "" {
		a.printf("\nDescription:\n")
		a.printBody(ctx, c, i.Description, i.Attachments, o.image)
	}

	journals, hidden := visibleJournals(i.Journals, o.comments)
	if hidden > 0 {
		a.printf("\n%d earlier comment(s) not shown. Use --comments to show all\n", hidden)
	}
	for _, j := range journals {
		a.printf("\n#%d %s, %s\n", j.ID, output.Line(nameOf(j.User)), output.Time(j.CreatedOn, a.Now(), format))
		if o.comments {
			for _, d := range j.Details {
				a.printf("  Changed %s from '%s' to '%s'\n", output.Line(d.Name), detailValue(d.OldValue), detailValue(d.NewValue))
			}
		}
		if strings.TrimSpace(j.Notes) != "" {
			a.printBody(ctx, c, j.Notes, i.Attachments, o.image)
		}
	}
	if len(i.Attachments) > 0 {
		a.printf("\nAttachments:\n")
		return a.attachmentTable(i.Attachments, format)
	}
	return nil
}

// visibleJournals は表示する履歴と、省いたコメントの件数を返す。
func visibleJournals(all []redmine.Journal, comments bool) ([]redmine.Journal, int) {
	if comments {
		return all, 0
	}
	var latest []redmine.Journal
	count := 0
	for _, j := range all {
		if strings.TrimSpace(j.Notes) != "" {
			latest = []redmine.Journal{j}
			count++
		}
	}
	return latest, max(0, count-1)
}

func detailValue(s *string) string {
	if s == nil {
		return ""
	}
	return output.Line(*s)
}

// printBody は本文を字下げして書き、画像の参照がある行の下に画像を表示する。
func (a *App) printBody(ctx context.Context, c *conn, text string, attachments []redmine.Attachment, images bool) {
	for _, line := range strings.Split(strings.TrimRight(output.Text(text), "\n"), "\n") {
		a.printf("  %s\n", line)
		if !images {
			continue
		}
		for _, m := range imageRef.FindAllStringSubmatch(line, -1) {
			name, width := strings.TrimSpace(m[1]+m[3]+m[4]), imageWidth
			if m[2] == "thumbnail" {
				width = thumbnailWidth
			}
			if file := findImage(attachments, name); file != nil {
				a.printImage(ctx, c, file, width)
			}
		}
	}
}

func findImage(attachments []redmine.Attachment, name string) *redmine.Attachment {
	for i, file := range attachments {
		if strings.EqualFold(file.Filename, name) && isImage(file) {
			return &attachments[i]
		}
	}
	return nil
}

func isImage(file redmine.Attachment) bool {
	return strings.HasPrefix(strings.ToLower(file.ContentType), "image/")
}

// printImage は画像を書く。表示できない画像があっても、残りの出力は続ける。
func (a *App) printImage(ctx context.Context, c *conn, file *redmine.Attachment, width int) {
	body, err := c.Download(ctx, file.ID)
	if err == nil {
		defer body.Close()
		enableTerminalSequences()
		err = sixel.Write(a.Out, body, width)
	}
	if err != nil {
		fmt.Fprintf(a.Err, "Warning: cannot show %s: %s\n", output.Line(file.Filename), a.errorText(err))
	}
}
