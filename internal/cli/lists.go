package cli

import (
	"context"
	"errors"
	"strconv"
	"time"

	"github.com/spf13/cobra"

	"github.com/arstella-ltd/RedmineCLI/internal/config"
	"github.com/arstella-ltd/RedmineCLI/internal/output"
	"github.com/arstella-ltd/RedmineCLI/internal/redmine"
)

// listCommand は項目を取得して表か JSON で出力する list コマンドを作る。
func listCommand[T any](a *App, short string, header func() []string,
	fetch func(context.Context, *conn) ([]T, error), row func(*conn, T) []string) *cobra.Command {
	var asJSON bool
	cmd := &cobra.Command{
		Use:     "list",
		Aliases: []string{"ls"},
		Short:   short,
		Args:    cobra.NoArgs,
		RunE: func(cmd *cobra.Command, _ []string) error {
			c, err := a.connect()
			if err != nil {
				return err
			}
			items, err := fetch(cmd.Context(), c)
			if err != nil {
				return err
			}
			if asJSON || c.cfg.OutputFormat == config.OutputJSON {
				return output.JSON(a.Out, items)
			}
			t := output.Table{Header: header()}
			for _, item := range items {
				t.Rows = append(t.Rows, row(c, item))
			}
			return t.Render(a.Out, a.Width)
		},
	}
	cmd.Flags().BoolVar(&asJSON, "json", false, "Output in JSON format")
	return cmd
}

func columns(names ...string) func() []string {
	return func() []string { return names }
}

func (a *App) optionalTime(t *time.Time, format config.TimeFormat) string {
	if t == nil {
		return ""
	}
	return output.Time(*t, a.Now(), format)
}

func (a *App) userCommand() *cobra.Command {
	var limit int
	var all bool
	list := listCommand(a, "List users",
		func() []string {
			if all {
				return []string{"ID", "LOGIN", "NAME", "EMAIL", "CREATED"}
			}
			return []string{"ID", "LOGIN", "NAME", "CREATED"}
		},
		func(ctx context.Context, c *conn) ([]redmine.User, error) {
			if limit < 0 {
				return nil, errors.New("--limit cannot be negative")
			}
			if limit == 0 {
				limit = c.cfg.PageSize
			}
			return c.Users(ctx, limit)
		},
		func(c *conn, u redmine.User) []string {
			row := []string{strconv.Itoa(u.ID), u.Login, u.DisplayName()}
			if all {
				row = append(row, u.Mail)
			}
			return append(row, a.optionalTime(u.CreatedOn, c.cfg.TimeFormat))
		})
	list.Flags().IntVarP(&limit, "limit", "L", 0, "Maximum number of users (default: page_size setting, 30)")
	list.Flags().BoolVarP(&all, "all", "a", false, "Show email addresses")
	return group("user", "Manage users", list)
}

func (a *App) projectCommand() *cobra.Command {
	var public bool
	list := listCommand(a, "List projects",
		columns("ID", "IDENTIFIER", "NAME", "DESCRIPTION", "CREATED"),
		func(ctx context.Context, c *conn) ([]redmine.Project, error) {
			projects, err := c.Projects(ctx)
			if err != nil || !public {
				return projects, err
			}
			filtered := []redmine.Project{}
			for _, p := range projects {
				if p.IsPublic != nil && *p.IsPublic {
					filtered = append(filtered, p)
				}
			}
			return filtered, nil
		},
		func(c *conn, p redmine.Project) []string {
			return []string{strconv.Itoa(p.ID), p.Identifier, p.Name, p.Description, a.optionalTime(p.CreatedOn, c.cfg.TimeFormat)}
		})
	list.Flags().BoolVar(&public, "public", false, "Show only public projects")
	return group("project", "Manage projects", list)
}

func (a *App) statusCommand() *cobra.Command {
	return group("status", "Manage issue statuses", listCommand(a, "List issue statuses",
		columns("ID", "NAME", "CLOSED"),
		func(ctx context.Context, c *conn) ([]redmine.Status, error) { return c.Statuses(ctx) },
		func(_ *conn, s redmine.Status) []string {
			closed := "No"
			if s.Closed() {
				closed = "Yes"
			}
			return []string{strconv.Itoa(s.ID), s.Name, closed}
		}))
}

func (a *App) priorityCommand() *cobra.Command {
	return group("priority", "Manage issue priorities", listCommand(a, "List issue priorities",
		columns("ID", "NAME"),
		func(ctx context.Context, c *conn) ([]redmine.Named, error) { return c.Priorities(ctx) },
		func(_ *conn, p redmine.Named) []string { return []string{strconv.Itoa(p.ID), p.Name} }))
}

func (a *App) versionCommand() *cobra.Command {
	var project string
	list := listCommand(a, "List the target versions of a project",
		columns("ID", "NAME", "STATUS", "DUE DATE"),
		func(ctx context.Context, c *conn) ([]redmine.Version, error) {
			if project == "" {
				project = c.session.Profile.DefaultProject
			}
			if project == "" {
				return nil, errors.New("--project is required")
			}
			id, err := c.projectID(ctx, project)
			if err != nil {
				return nil, err
			}
			return c.Versions(ctx, strconv.Itoa(id))
		},
		func(_ *conn, v redmine.Version) []string {
			return []string{strconv.Itoa(v.ID), v.Name, v.Status, v.DueDate}
		})
	list.Flags().StringVarP(&project, "project", "p", "", "Project (identifier, name, or ID; default: default_project setting)")
	return group("version", "Manage target versions", list)
}
