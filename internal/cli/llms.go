package cli

import (
	"fmt"
	"strings"

	"github.com/spf13/cobra"
	"github.com/spf13/pflag"
)

const llmsIntro = `# RedmineCLI command reference for LLMs

redmine manages Redmine issues from the command line.

## Usage notes

- Use --json for machine-readable output. Results go to stdout; messages and errors go to stderr.
- The exit code is 0 on success and 1 on failure.
- Names can be used in place of IDs for projects, users, statuses, priorities, trackers, and versions. Use @me for the current user.
- issue list returns open issues by default. Use --status all to include closed issues.
- issue edit changes only the given fields. Use --assignee= to remove the assignee.
- Pass long text with --description-file FILE, or - to read stdin.

## Authentication

- Set REDMINE_API_KEY, and REDMINE_URL to choose the server, for non-interactive use.
- Or run: redmine auth login --url URL --with-token < token.txt
- The API key is stored in the OS keyring. redmine auth status shows the active source.

## Common tasks

` + "```bash" + `
redmine issue list -a @me --json
redmine issue list -p my-project -q "login error" --json
redmine issue view 123 --comments --json
redmine issue create -p my-project --subject "Fix login" --description-file body.md --json
redmine issue edit 123 --status Resolved --done-ratio 100 --notes "Fixed"
redmine issue comment 123 -m "Investigating"
redmine issue close 123 124 -m "Released"
redmine issue attachment download 123 -o ./files
` + "```" + `

## Commands
`

func (a *App) llmsCommand() *cobra.Command {
	return &cobra.Command{
		Use:   "llms",
		Short: "Print an LLM-friendly command reference",
		Args:  cobra.NoArgs,
		RunE: func(cmd *cobra.Command, _ []string) error {
			var b strings.Builder
			b.WriteString(llmsIntro)
			writeReference(&b, cmd.Root())
			b.WriteString("\n## Global options\n\n")
			writeFlags(&b, cmd.Root().PersistentFlags())
			writeFlags(&b, cmd.Root().LocalNonPersistentFlags())
			a.printf("%s", b.String())
			return nil
		},
	}
}

// writeReference は実際のコマンド定義から、実行できるコマンドの一覧を書く。
func writeReference(b *strings.Builder, parent *cobra.Command) {
	for _, cmd := range parent.Commands() {
		if !cmd.IsAvailableCommand() || cmd.Name() == "help" || cmd.Name() == "completion" {
			continue
		}
		if cmd.HasSubCommands() {
			writeReference(b, cmd)
			continue
		}
		fmt.Fprintf(b, "\n### %s\n\n%s\n\n", cmd.UseLine(), cmd.Short)
		writeFlags(b, cmd.LocalNonPersistentFlags())
	}
}

func writeFlags(b *strings.Builder, flags *pflag.FlagSet) {
	flags.VisitAll(func(f *pflag.Flag) {
		if f.Hidden || f.Name == "help" {
			return
		}
		name := "--" + f.Name
		if f.Shorthand != "" {
			name = "-" + f.Shorthand + ", " + name
		}
		if kind := f.Value.Type(); kind != "bool" {
			name += " <" + kind + ">"
		}
		fmt.Fprintf(b, "- `%s`: %s\n", name, f.Usage)
	})
}
