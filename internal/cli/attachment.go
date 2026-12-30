package cli

import (
	"context"
	"errors"
	"fmt"
	"io"
	"io/fs"
	"os"
	"path/filepath"
	"regexp"
	"runtime"
	"strconv"
	"strings"
	"time"

	"github.com/spf13/cobra"

	"github.com/arstella-ltd/RedmineCLI/internal/config"
	"github.com/arstella-ltd/RedmineCLI/internal/output"
	"github.com/arstella-ltd/RedmineCLI/internal/redmine"
)

func (a *App) issueAttachmentCommand() *cobra.Command {
	return group("attachment", "Manage the attachments of an issue",
		a.issueAttachmentListCommand(), a.issueAttachmentDownloadCommand())
}

func (a *App) issueAttachmentListCommand() *cobra.Command {
	var asJSON bool
	cmd := &cobra.Command{
		Use:     "list <issue-id>",
		Aliases: []string{"ls"},
		Short:   "List the attachments of an issue",
		Args:    cobra.ExactArgs(1),
		RunE: func(cmd *cobra.Command, args []string) error {
			c, issue, err := a.fetchIssue(cmd.Context(), args[0])
			if err != nil {
				return err
			}
			if asJSON || c.cfg.OutputFormat == config.OutputJSON {
				return output.JSON(a.Out, append([]redmine.Attachment{}, issue.Attachments...))
			}
			if len(issue.Attachments) == 0 {
				fmt.Fprintf(a.Err, "Issue #%d has no attachments\n", issue.ID)
				return nil
			}
			return a.attachmentTable(issue.Attachments, c.cfg.TimeFormat)
		},
	}
	cmd.Flags().BoolVar(&asJSON, "json", false, "Output in JSON format")
	return cmd
}

func (a *App) issueAttachmentDownloadCommand() *cobra.Command {
	var dir string
	cmd := &cobra.Command{
		Use:   "download <issue-id>",
		Short: "Download all attachments of an issue",
		Long:  "Download all attachments of an issue. Existing files are kept, and a number is added to the new file name.",
		Args:  cobra.ExactArgs(1),
		RunE: func(cmd *cobra.Command, args []string) error {
			c, issue, err := a.fetchIssue(cmd.Context(), args[0])
			if err != nil {
				return err
			}
			if len(issue.Attachments) == 0 {
				fmt.Fprintf(a.Err, "Issue #%d has no attachments\n", issue.ID)
				return nil
			}
			failed := false
			for _, file := range issue.Attachments {
				path, err := c.save(cmd.Context(), file, dir, keepBoth)
				if err != nil {
					failed = true
					fmt.Fprintf(a.Err, "Error: cannot download %s: %s\n", output.Line(file.Filename), a.errorText(err))
					continue
				}
				a.printf("Downloaded %s\n", path)
			}
			if failed {
				return exitError(1)
			}
			return nil
		},
	}
	cmd.Flags().StringVarP(&dir, "output", "o", ".", "Output directory")
	// 全件の取得が既定になったため不要だが、C# 版の指定を受け付ける。
	cmd.Flags().Bool("all", true, "Download all attachments")
	_ = cmd.Flags().MarkHidden("all")
	return cmd
}

func (a *App) fetchIssue(ctx context.Context, arg string) (*conn, *redmine.Issue, error) {
	id, err := parseID("issue", arg)
	if err != nil {
		return nil, nil, err
	}
	c, err := a.connect()
	if err != nil {
		return nil, nil, err
	}
	issue, err := c.Issue(ctx, id)
	return c, issue, err
}

func (a *App) attachmentCommand() *cobra.Command {
	return group("attachment", "Manage attachments", a.attachmentDownloadCommand(), a.attachmentViewCommand())
}

func (a *App) attachmentDownloadCommand() *cobra.Command {
	var dir string
	var force bool
	cmd := &cobra.Command{
		Use:   "download <id>",
		Short: "Download an attachment",
		Args:  cobra.ExactArgs(1),
		RunE: func(cmd *cobra.Command, args []string) error {
			c, file, err := a.fetchAttachment(cmd.Context(), args[0])
			if err != nil {
				return err
			}
			mode := failIfExists
			if force {
				mode = overwrite
			}
			path, err := c.save(cmd.Context(), *file, dir, mode)
			if errors.Is(err, fs.ErrExist) {
				return fmt.Errorf("%s already exists. Use --force to overwrite it", path)
			}
			if err != nil {
				return err
			}
			a.printf("Downloaded %s\n", path)
			return nil
		},
	}
	cmd.Flags().StringVarP(&dir, "output", "o", ".", "Output directory")
	cmd.Flags().BoolVarP(&force, "force", "f", false, "Overwrite an existing file")
	return cmd
}

func (a *App) attachmentViewCommand() *cobra.Command {
	var asJSON, image bool
	cmd := &cobra.Command{
		Use:   "view <id>",
		Short: "View attachment details",
		Args:  cobra.ExactArgs(1),
		RunE: func(cmd *cobra.Command, args []string) error {
			c, file, err := a.fetchAttachment(cmd.Context(), args[0])
			if err != nil {
				return err
			}
			if asJSON || c.cfg.OutputFormat == config.OutputJSON && !image {
				return output.JSON(a.Out, file)
			}
			a.printf("#%d %s\n\n", file.ID, output.Line(file.Filename))
			for _, row := range [][2]string{
				{"Size", output.Size(file.Filesize)},
				{"Type", file.ContentType},
				{"Description", file.Description},
				{"Author", nameOf(file.Author)},
				{"Created", output.Time(file.CreatedOn, a.Now(), c.cfg.TimeFormat)},
				{"URL", file.ContentURL},
			} {
				if row[1] != "" {
					a.printf("%-12s %s\n", row[0]+":", output.Line(row[1]))
				}
			}
			if image {
				if !isImage(*file) {
					return fmt.Errorf("attachment #%d is not an image", file.ID)
				}
				a.printf("\n")
				a.printImage(cmd.Context(), c, file, imageWidth)
			}
			return nil
		},
	}
	cmd.Flags().BoolVar(&asJSON, "json", false, "Output in JSON format")
	cmd.Flags().BoolVar(&image, "image", false, "Show the image with Sixel graphics")
	return cmd
}

func (a *App) fetchAttachment(ctx context.Context, arg string) (*conn, *redmine.Attachment, error) {
	id, err := parseID("attachment", arg)
	if err != nil {
		return nil, nil, err
	}
	c, err := a.connect()
	if err != nil {
		return nil, nil, err
	}
	file, err := c.Attachment(ctx, id)
	return c, file, err
}

func (a *App) attachmentTable(files []redmine.Attachment, format config.TimeFormat) error {
	t := output.Table{Header: []string{"ID", "FILENAME", "SIZE", "TYPE", "AUTHOR", "CREATED"}}
	for _, f := range files {
		t.Rows = append(t.Rows, []string{
			strconv.Itoa(f.ID), f.Filename, output.Size(f.Filesize), f.ContentType, nameOf(f.Author),
			output.Time(f.CreatedOn, a.Now(), format),
		})
	}
	return t.Render(a.Out, a.Width)
}

// existing は保存先に同名のファイルがあるときの扱い。
type existing int

const (
	failIfExists existing = iota
	overwrite
	keepBoth
)

// save は添付ファイルを dir に保存し、そのパスを返す。
func (c *conn) save(ctx context.Context, file redmine.Attachment, dir string, mode existing) (path string, err error) {
	name := safeFilename(file.Filename)
	path = filepath.Join(dir, name)
	if mode == failIfExists {
		if _, err := os.Lstat(path); err == nil {
			return path, fs.ErrExist
		}
	}
	if err := os.MkdirAll(dir, 0o755); err != nil {
		return path, err
	}
	body, err := c.Download(ctx, file.ID)
	if err != nil {
		return path, err
	}
	defer body.Close()
	if mode == overwrite {
		tmp, err := os.CreateTemp(dir, ".redmine-*.tmp")
		if err != nil {
			return path, err
		}
		defer os.Remove(tmp.Name())
		_, err = io.Copy(tmp, body)
		if closeErr := tmp.Close(); err == nil {
			err = closeErr
		}
		if err != nil {
			return path, err
		}
		return path, renameFile(tmp.Name(), path)
	}

	ext := filepath.Ext(name)
	for n := 1; ; n++ {
		// 排他的に作成したファイルへ直接書き込み、失敗時だけ削除する。
		// 空ファイルを作って閉じた直後に os.Rename で上書きすると、Windows の
		// Defender やインデクサーによる一時ロックで Access is denied になり得る。
		dst, err := os.OpenFile(path, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0o644)
		if err == nil {
			_, copyErr := io.Copy(dst, body)
			closeErr := dst.Close()
			if copyErr != nil {
				os.Remove(path)
				return path, copyErr
			}
			if closeErr != nil {
				os.Remove(path)
				return path, closeErr
			}
			return path, nil
		}
		if !errors.Is(err, fs.ErrExist) || mode == failIfExists {
			return path, err
		}
		path = filepath.Join(dir, fmt.Sprintf("%s_%d%s", strings.TrimSuffix(name, ext), n, ext))
	}
}

func renameFile(oldPath, newPath string) error {
	var err error
	for attempt := range 5 {
		err = os.Rename(oldPath, newPath)
		if err == nil || runtime.GOOS != "windows" || !errors.Is(err, fs.ErrPermission) {
			return err
		}
		time.Sleep(time.Duration(attempt+1) * 10 * time.Millisecond)
	}
	return err
}

var reservedName = regexp.MustCompile(`(?i)^(con|prn|aux|nul|com[0-9]|lpt[0-9])(\.|$)`)

// safeFilename はサーバーが返したファイル名から、保存先の外を指す部分と
// Windows で使えない文字を除く。
func safeFilename(name string) string {
	name = name[strings.LastIndexAny(name, `/\`)+1:]
	name = strings.Map(func(r rune) rune {
		if r < ' ' || r == 0x7f || strings.ContainsRune(`<>:"|?*`, r) {
			return -1
		}
		return r
	}, name)
	name = strings.TrimRight(name, ". ")
	if name == "" {
		return "attachment"
	}
	if reservedName.MatchString(name) {
		return "_" + name
	}
	return name
}
