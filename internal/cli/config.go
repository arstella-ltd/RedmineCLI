package cli

import (
	"fmt"
	"slices"
	"strconv"
	"strings"

	"github.com/spf13/cobra"

	"github.com/arstella-ltd/RedmineCLI/internal/config"
	"github.com/arstella-ltd/RedmineCLI/internal/output"
)

// setting は config コマンドで読み書きできる 1 項目。
type setting struct {
	key     string
	aliases []string // C# 版と README で使っていたキー名
	get     func(*config.Config) string
	set     func(*config.Config, string) error
}

var settings = []setting{
	{
		key: "current_profile",
		get: func(c *config.Config) string { return c.CurrentProfile },
		set: func(c *config.Config, v string) error {
			if _, ok := c.Profiles[v]; !ok {
				return fmt.Errorf("profile %q does not exist", v)
			}
			c.CurrentProfile = v
			return nil
		},
	},
	{
		key:     "default_project",
		aliases: []string{"default-project"},
		get:     func(c *config.Config) string { return c.Profiles[c.CurrentProfile].DefaultProject },
		set: func(c *config.Config, v string) error {
			p, ok := c.Profiles[c.CurrentProfile]
			if !ok {
				return fmt.Errorf("profile %q does not exist. Run 'redmine auth login' first", c.CurrentProfile)
			}
			p.DefaultProject = v
			c.Profiles[c.CurrentProfile] = p
			return nil
		},
	},
	{
		key:     "time_format",
		aliases: []string{"time.format"},
		get:     func(c *config.Config) string { return string(c.TimeFormat) },
		set: func(c *config.Config, v string) error {
			f := config.TimeFormat(strings.ToLower(v))
			if !slices.Contains([]config.TimeFormat{config.TimeRelative, config.TimeAbsolute, config.TimeUTC}, f) {
				return fmt.Errorf("invalid time_format %q (use relative, absolute, or utc)", v)
			}
			c.TimeFormat = f
			return nil
		},
	},
	{
		key:     "output_format",
		aliases: []string{"defaultformat"},
		get:     func(c *config.Config) string { return string(c.OutputFormat) },
		set: func(c *config.Config, v string) error {
			f := config.OutputFormat(strings.ToLower(v))
			if f != config.OutputTable && f != config.OutputJSON {
				return fmt.Errorf("invalid output_format %q (use table or json)", v)
			}
			c.OutputFormat = f
			return nil
		},
	},
	{
		key:     "page_size",
		aliases: []string{"pagesize"},
		get:     func(c *config.Config) string { return strconv.Itoa(c.PageSize) },
		set: func(c *config.Config, v string) error {
			n, err := strconv.Atoi(v)
			if err != nil || n < 1 || n > 100 {
				return fmt.Errorf("invalid page_size %q (use a number from 1 to 100)", v)
			}
			c.PageSize = n
			return nil
		},
	},
}

func findSetting(key string) (setting, error) {
	key = strings.ToLower(key)
	var keys []string
	for _, s := range settings {
		if s.key == key || slices.Contains(s.aliases, key) {
			return s, nil
		}
		keys = append(keys, s.key)
	}
	return setting{}, fmt.Errorf("unknown configuration key %q. Available keys: %s", key, strings.Join(keys, ", "))
}

func (a *App) configCommand() *cobra.Command {
	var keys []string
	for _, s := range settings {
		keys = append(keys, s.key)
	}
	help := "\n\nAvailable keys: " + strings.Join(keys, ", ")

	set := &cobra.Command{
		Use:   "set <key> <value>",
		Short: "Set a configuration value",
		Long:  "Set a configuration value." + help,
		Args:  cobra.ExactArgs(2),
		RunE: func(_ *cobra.Command, args []string) error {
			s, err := findSetting(args[0])
			if err != nil {
				return err
			}
			m, cfg, err := a.load()
			if err != nil {
				return err
			}
			if err := s.set(cfg, args[1]); err != nil {
				return err
			}
			if err := m.Store.Save(cfg); err != nil {
				return err
			}
			a.printf("%s = %s\n", s.key, s.get(cfg))
			return nil
		},
	}
	get := &cobra.Command{
		Use:   "get <key>",
		Short: "Print a configuration value",
		Long:  "Print a configuration value." + help,
		Args:  cobra.ExactArgs(1),
		RunE: func(_ *cobra.Command, args []string) error {
			s, err := findSetting(args[0])
			if err != nil {
				return err
			}
			_, cfg, err := a.load()
			if err != nil {
				return err
			}
			a.printf("%s\n", s.get(cfg))
			return nil
		},
	}
	list := &cobra.Command{
		Use:     "list",
		Aliases: []string{"ls"},
		Short:   "List configuration values",
		Args:    cobra.NoArgs,
		RunE: func(*cobra.Command, []string) error {
			_, cfg, err := a.load()
			if err != nil {
				return err
			}
			t := output.Table{Header: []string{"KEY", "VALUE"}}
			for _, s := range settings {
				t.Rows = append(t.Rows, []string{s.key, s.get(cfg)})
			}
			return t.Render(a.Out, a.Width)
		},
	}
	return group("config", "Manage configuration", set, get, list)
}
