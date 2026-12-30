package cli

import (
	"fmt"
	"strings"

	"github.com/spf13/cobra"
	"github.com/spf13/pflag"

	redminecli "github.com/arstella-ltd/RedmineCLI"
)

// version はリリースビルドで -ldflags により上書きする。
var version = "0.9.3"

func init() {
	// Windows で起動のたびに行う、エクスプローラーからの起動かどうかの判定を
	// 止める。全プロセスの一覧を取得するため、起動が遅くなる。
	cobra.MousetrapHelpText = ""
}

func (a *App) rootCommand() *cobra.Command {
	var license bool
	root := &cobra.Command{
		Use:           "redmine",
		Short:         "A GitHub CLI-like tool for managing Redmine tickets",
		Version:       version,
		Args:          cobra.ArbitraryArgs,
		SilenceErrors: true,
		SilenceUsage:  true,
		RunE: func(cmd *cobra.Command, args []string) error {
			if license {
				a.printf("%s\n\n%s", strings.TrimSpace(redminecli.License), redminecli.ThirdPartyNotices)
				return nil
			}
			if len(args) > 0 {
				return unknownCommand(cmd, args[0])
			}
			return cmd.Help()
		},
	}
	root.SetVersionTemplate("{{.Version}}\n")
	root.SetIn(a.In)
	root.SetOut(a.Out)
	root.SetErr(a.Err)
	root.Flags().BoolVar(&license, "license", false, "Show license information")
	root.PersistentFlags().BoolVar(&a.verbose, "verbose", false, "Show HTTP requests on stderr (API keys are never shown)")
	root.AddCommand(
		a.authCommand(),
		a.issueCommand(),
		a.attachmentCommand(),
		a.configCommand(),
		a.userCommand(),
		a.projectCommand(),
		a.statusCommand(),
		a.priorityCommand(),
		a.versionCommand(),
		a.llmsCommand(),
	)
	return root
}

// group はサブコマンドをまとめるだけのコマンドを作る。
func group(use, short string, children ...*cobra.Command) *cobra.Command {
	cmd := &cobra.Command{
		Use:   use,
		Short: short,
		Args:  cobra.ArbitraryArgs,
		RunE: func(cmd *cobra.Command, args []string) error {
			if len(args) > 0 {
				return unknownCommand(cmd, args[0])
			}
			return cmd.Help()
		},
	}
	cmd.AddCommand(children...)
	return cmd
}

func unknownCommand(cmd *cobra.Command, name string) error {
	msg := fmt.Sprintf("unknown command %q for %q", name, cmd.CommandPath())
	if s := cmd.SuggestionsFor(name); len(s) > 0 {
		msg += ". Did you mean " + strings.Join(s, " or ") + "?"
	}
	return fmt.Errorf("%s. Run '%s --help' for usage", msg, cmd.CommandPath())
}

// renameFlags は C# 版のオプション名を現在の名前として受け付ける。
func renameFlags(cmd *cobra.Command, renamed map[string]string) {
	cmd.Flags().SetNormalizeFunc(func(_ *pflag.FlagSet, name string) pflag.NormalizedName {
		if current, ok := renamed[name]; ok {
			name = current
		}
		return pflag.NormalizedName(name)
	})
}
