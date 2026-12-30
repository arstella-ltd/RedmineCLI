package cli

import (
	"context"
	"errors"
	"fmt"
	"strconv"
	"strings"

	"github.com/arstella-ltd/RedmineCLI/internal/redmine"
)

// numericID は正の整数の ID を返す。
func numericID(s string) (int, bool) {
	id, err := strconv.Atoi(s)
	return id, err == nil && id > 0
}

func parseID(kind, s string) (int, error) {
	id, ok := numericID(strings.TrimPrefix(s, "#"))
	if !ok {
		return 0, fmt.Errorf("invalid %s ID %q", kind, s)
	}
	return id, nil
}

// lookup は値を ID に変える。数値は ID とみなし、それ以外は名前で探す。
func lookup[T any](kind, value string, fetch func() ([]T, error), id func(T) int, names func(T) []string) (int, error) {
	if n, ok := numericID(value); ok {
		return n, nil
	}
	items, err := fetch()
	if err != nil {
		return 0, fmt.Errorf("cannot look up %s %q: %w", kind, value, err)
	}
	var matches []int
	var available []string
	for _, item := range items {
		candidates := names(item)
		available = append(available, candidates[0])
		for _, name := range candidates {
			if strings.EqualFold(name, value) {
				matches = append(matches, id(item))
				break
			}
		}
	}
	switch len(matches) {
	case 1:
		return matches[0], nil
	case 0:
		msg := fmt.Sprintf("%s %q not found", kind, value)
		if n := len(available); n > 0 && n <= 20 {
			msg += ". Available: " + strings.Join(available, ", ")
		}
		return 0, errors.New(msg)
	}
	return 0, fmt.Errorf("%s %q is ambiguous (IDs: %s). Specify the ID", kind, value, strings.Trim(fmt.Sprint(matches), "[]"))
}

func namedID(n redmine.Named) int         { return n.ID }
func namedNames(n redmine.Named) []string { return []string{n.Name} }

func (c *conn) projectID(ctx context.Context, value string) (int, error) {
	return lookup("project", value,
		func() ([]redmine.Project, error) { return c.Projects(ctx) },
		func(p redmine.Project) int { return p.ID },
		func(p redmine.Project) []string { return []string{p.Identifier, p.Name} })
}

func (c *conn) userID(ctx context.Context, value string) (int, error) {
	if value == "@me" {
		user, err := c.CurrentUser(ctx)
		if err != nil {
			return 0, err
		}
		return user.ID, nil
	}
	return lookup("user", value,
		func() ([]redmine.User, error) { return c.Users(ctx, 0) },
		func(u redmine.User) int { return u.ID },
		func(u redmine.User) []string {
			return []string{u.Login, u.FirstName + " " + u.LastName, u.LastName + " " + u.FirstName}
		})
}

func (c *conn) statusID(ctx context.Context, value string) (int, error) {
	return lookup("status", value,
		func() ([]redmine.Status, error) { return c.Statuses(ctx) },
		func(s redmine.Status) int { return s.ID },
		func(s redmine.Status) []string { return []string{s.Name} })
}

func (c *conn) priorityID(ctx context.Context, value string) (int, error) {
	return lookup("priority", value,
		func() ([]redmine.Named, error) { return c.Priorities(ctx) }, namedID, namedNames)
}

func (c *conn) trackerID(ctx context.Context, value string) (int, error) {
	return lookup("tracker", value,
		func() ([]redmine.Named, error) { return c.Trackers(ctx) }, namedID, namedNames)
}

// versionID は対象バージョンの ID を返す。project は名前で探すときだけ呼ぶ。
func (c *conn) versionID(ctx context.Context, value string, project func() (int, error)) (int, error) {
	return lookup("version", value,
		func() ([]redmine.Version, error) {
			id, err := project()
			if err != nil {
				return nil, err
			}
			return c.Versions(ctx, strconv.Itoa(id))
		},
		func(v redmine.Version) int { return v.ID },
		func(v redmine.Version) []string { return []string{v.Name} })
}
