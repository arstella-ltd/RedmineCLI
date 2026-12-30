// redmine は Redmine のチケットを操作するコマンドラインツール。
package main

import (
	"context"
	"os"
	"os/signal"

	"github.com/arstella-ltd/RedmineCLI/internal/cli"
)

func main() {
	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt)
	code := cli.NewApp().Run(ctx, os.Args[1:])
	stop()
	os.Exit(code)
}
