package cli

import (
	"errors"
	"fmt"
	"io"
	"strings"

	"github.com/spf13/cobra"

	"github.com/arstella-ltd/RedmineCLI/internal/config"
)

func (a *App) authCommand() *cobra.Command {
	return group("auth", "Manage authentication", a.loginCommand(), a.authStatusCommand(), a.logoutCommand())
}

func (a *App) loginCommand() *cobra.Command {
	var url, name string
	var withToken, insecure bool
	cmd := &cobra.Command{
		Use:   "login",
		Short: "Log in to a Redmine server with an API key",
		Long: `Log in to a Redmine server with an API key.

The API key is read from a hidden prompt, or from stdin with --with-token.
It is verified against the server and then saved in the OS keyring.
With --insecure-storage it is saved in plain text in credentials.yml instead.`,
		Example: `  redmine auth login --url https://redmine.example.com
  redmine auth login --url https://redmine.example.com --with-token < token.txt`,
		Args: cobra.NoArgs,
		RunE: func(cmd *cobra.Command, _ []string) error {
			m, cfg, err := a.load()
			if err != nil {
				return err
			}
			if name = strings.TrimSpace(name); name == "" {
				return errors.New("--profile cannot be empty")
			}
			existing := cfg.Profiles[name]
			if url == "" {
				if url, err = a.loginURL(existing.URL, withToken); err != nil {
					return err
				}
			}
			if url, err = config.NormalizeURL(url); err != nil {
				return err
			}
			key, err := a.readAPIKey(withToken)
			if err != nil {
				return err
			}
			user, err := a.client(url, key).CurrentUser(cmd.Context())
			if err != nil {
				return fmt.Errorf("login failed: %w", err)
			}

			profile := config.Profile{URL: url, AuthStorage: config.StorageKeyring, UserName: user.Login}
			if insecure {
				profile.AuthStorage = config.StorageFile
			}
			if existing.URL == url {
				profile.DefaultProject = existing.DefaultProject
			}
			if err := m.Save(cfg, name, profile, key); err != nil {
				return err
			}
			a.printf("Logged in to %s as %s (profile: %s, storage: %s)\n", url, user.DisplayName(), name, profile.AuthStorage)
			if a.Getenv("REDMINE_API_KEY") != "" {
				fmt.Fprintln(a.Err, "Warning: REDMINE_API_KEY is set and takes priority over the saved API key")
			}
			return nil
		},
	}
	f := cmd.Flags()
	f.StringVar(&url, "url", "", "Redmine server URL")
	f.StringVar(&name, "profile", config.DefaultProfile, "Profile name")
	f.BoolVar(&withToken, "with-token", false, "Read the API key from stdin")
	f.BoolVar(&insecure, "insecure-storage", false, "Save the API key in plain text instead of the OS keyring")
	return cmd
}

func (a *App) loginURL(saved string, withToken bool) (string, error) {
	if withToken || !a.Interactive {
		if saved == "" {
			return "", errors.New("--url is required when stdin is not a terminal or --with-token is used")
		}
		return saved, nil
	}
	label := "Redmine server URL"
	if saved != "" {
		label += " [" + saved + "]"
	}
	url, err := a.prompt(label)
	if url == "" {
		url = saved
	}
	return url, err
}

func (a *App) readAPIKey(withToken bool) (string, error) {
	var key string
	switch {
	case withToken:
		data, err := io.ReadAll(io.LimitReader(a.In, 4096))
		if err != nil {
			return "", fmt.Errorf("cannot read the API key from stdin: %w", err)
		}
		// Windows PowerShell のパイプは先頭に BOM を付けることがある。
		key = strings.TrimPrefix(string(data), "\ufeff")
	case a.Interactive:
		fmt.Fprint(a.Err, "API key (input is hidden): ")
		secret, err := a.ReadSecret()
		fmt.Fprintln(a.Err)
		if err != nil {
			return "", fmt.Errorf("cannot read the API key: %w", err)
		}
		key = secret
	default:
		return "", errors.New("stdin is not a terminal. Use --with-token to read the API key from stdin")
	}
	key = strings.TrimSpace(key)
	if key == "" {
		return "", errors.New("the API key is empty")
	}
	// HTTP ヘッダーに使えない文字は、送信時のエラーに値が出る前に拒む。
	if strings.ContainsFunc(key, func(r rune) bool { return r <= ' ' || r > '~' }) {
		return "", errors.New("the API key contains invalid characters")
	}
	return key, nil
}

func (a *App) authStatusCommand() *cobra.Command {
	return &cobra.Command{
		Use:   "status",
		Short: "Show the active profile and check the connection",
		Args:  cobra.NoArgs,
		RunE: func(cmd *cobra.Command, _ []string) error {
			m, cfg, err := a.load()
			if err != nil {
				return err
			}
			profile, err := m.Target(cfg)
			if err != nil {
				return err
			}
			a.printf("Profile:     %s\nURL:         %s\n", cfg.CurrentProfile, profile.URL)
			session, err := m.Resolve(cfg)
			if err != nil {
				return err
			}
			a.printf("Auth source: %s\n", session.Source)
			user, err := a.client(profile.URL, session.APIKey).CurrentUser(cmd.Context())
			if err != nil {
				a.printf("Connection:  failed\n")
				return err
			}
			a.printf("Connection:  OK\nUser:        %s (%s)\n", user.DisplayName(), user.Login)
			return nil
		},
	}
}

func (a *App) logoutCommand() *cobra.Command {
	var name string
	cmd := &cobra.Command{
		Use:   "logout",
		Short: "Remove the stored API key",
		Args:  cobra.NoArgs,
		RunE: func(*cobra.Command, []string) error {
			m, cfg, err := a.load()
			if err != nil {
				return err
			}
			if name == "" {
				name = cfg.CurrentProfile
			}
			removed, err := m.Delete(cfg, name)
			if err != nil {
				return err
			}
			if removed {
				a.printf("Removed the API key for profile %s\n", name)
			} else {
				a.printf("No API key is stored for profile %s\n", name)
			}
			if a.Getenv("REDMINE_API_KEY") != "" {
				fmt.Fprintln(a.Err, "Warning: REDMINE_API_KEY is still set and will be used")
			}
			return nil
		},
	}
	cmd.Flags().StringVar(&name, "profile", "", "Profile name (default: the current profile)")
	return cmd
}
