//! 表、JSON、色付けなどの出力。

use comfy_table::{ContentArrangement, Table, presets};
use jiff::Timestamp;
use serde::Serialize;

use crate::api::Client;
use crate::config::{Config, TimeFormat};
use crate::context::Context;
use crate::error::{Error, Result};
use crate::models::{Attachment, Issue, Journal};
use crate::{sixel, time};

const IMAGE_WIDTH: u32 = 200;
const THUMBNAIL_WIDTH: u32 = 100;

#[derive(Clone, Copy)]
pub enum Style {
    Bold,
    Dim,
    Green,
    Yellow,
}

pub fn paint(ctx: &Context, style: Style, text: &str) -> String {
    if !ctx.color {
        return text.to_owned();
    }
    let code = match style {
        Style::Bold => 1,
        Style::Dim => 2,
        Style::Green => 32,
        Style::Yellow => 33,
    };
    format!("\x1b[{code}m{text}\x1b[0m")
}

/// サーバーから届いた文字列が端末を操作しないよう、改行とタブ以外の制御文字を除く。
pub fn clean(text: &str) -> String {
    text.chars()
        .filter(|c| !c.is_control() || matches!(c, '\n' | '\t'))
        .collect()
}

/// 1 行に収める文字列。
fn single_line(text: &str) -> String {
    clean(text).replace(['\n', '\t'], " ")
}

pub fn json(ctx: &mut Context, value: &impl Serialize) -> Result<()> {
    let text = serde_json::to_string_pretty(value).expect("output models always serialize to JSON");
    Ok(writeln!(ctx.out, "{text}")?)
}

pub fn success(ctx: &mut Context, message: &str) -> Result<()> {
    let mark = paint(ctx, Style::Green, "✓");
    Ok(writeln!(ctx.out, "{mark} {}", single_line(message))?)
}

pub fn issue_link(ctx: &mut Context, client: &Client, id: u32) -> Result<()> {
    let url = client.base().join(&format!("issues/{id}"));
    let line = paint(ctx, Style::Dim, &format!("View at: {url}"));
    Ok(writeln!(ctx.out, "{line}")?)
}

pub fn table<const N: usize>(
    ctx: &mut Context,
    headers: [&str; N],
    rows: impl IntoIterator<Item = [String; N]>,
) -> Result<()> {
    let mut table = Table::new();
    table
        .load_preset(presets::UTF8_FULL_CONDENSED)
        .set_header(headers);
    if let Some(width) = ctx.width {
        table
            .set_width(width)
            .set_content_arrangement(ContentArrangement::Dynamic);
    }
    for row in rows {
        table.add_row(row.map(|cell| single_line(&cell)));
    }
    Ok(writeln!(ctx.out, "{table}")?)
}

pub fn wants_json(flag: bool, config: &Config) -> bool {
    flag || config.output_format == crate::config::OutputFormat::Json
}

/// 時刻の表示形式と基準時刻。
#[derive(Clone, Copy)]
pub struct Clock {
    format: TimeFormat,
    now: Timestamp,
}

impl Clock {
    pub fn new(config: &Config, absolute: bool) -> Self {
        Self {
            format: if absolute {
                TimeFormat::Absolute
            } else {
                config.time_format
            },
            now: Timestamp::now(),
        }
    }

    pub fn show(&self, value: Option<&str>) -> String {
        value.map_or(String::new(), |value| {
            time::format(value, self.format, self.now)
        })
    }
}

pub fn file_size(bytes: u64) -> String {
    let mut size = bytes as f64;
    let mut unit = "B";
    for larger in ["KB", "MB", "GB", "TB"] {
        if size < 1024.0 {
            break;
        }
        size /= 1024.0;
        unit = larger;
    }
    // 小数 2 桁までとし、末尾の 0 は付けない。
    format!("{} {unit}", (size * 100.0).round() / 100.0)
}

fn name_or<'a>(name: Option<&'a str>, missing: &'a str) -> &'a str {
    name.filter(|name| !name.is_empty()).unwrap_or(missing)
}

macro_rules! name {
    ($value:expr, $missing:expr) => {
        name_or($value.as_ref().map(|value| value.name.as_str()), $missing)
    };
}

pub fn issues(ctx: &mut Context, issues: &[Issue], clock: Clock) -> Result<()> {
    if issues.is_empty() {
        return Ok(writeln!(ctx.out, "No issues found.")?);
    }
    table(
        ctx,
        [
            "ID", "Subject", "Priority", "Status", "Assignee", "Project", "Due Date", "Updated",
        ],
        issues.iter().map(|issue| {
            [
                issue.id.to_string(),
                issue.subject.clone(),
                name!(issue.priority, "Unknown").to_owned(),
                name!(issue.status, "Unknown").to_owned(),
                name!(issue.assigned_to, "Unassigned").to_owned(),
                name!(issue.project, "No Project").to_owned(),
                issue.due_date().unwrap_or("Not set").to_owned(),
                clock.show(issue.updated_on.as_deref()),
            ]
        }),
    )
}

pub fn attachments(ctx: &mut Context, attachments: &[Attachment], clock: Clock) -> Result<()> {
    table(
        ctx,
        ["ID", "Filename", "Size", "Type", "Author", "Created"],
        attachments.iter().map(|attachment| {
            [
                attachment.id.to_string(),
                attachment.filename.clone(),
                file_size(attachment.filesize),
                attachment.content_type.clone().unwrap_or_default(),
                name!(attachment.author, "Unknown").to_owned(),
                clock.show(attachment.created_on.as_deref()),
            ]
        }),
    )
}

/// ラベルを揃えた「項目: 値」の並び。
pub fn properties(ctx: &mut Context, rows: &[(&str, String)]) -> Result<()> {
    let width = rows.iter().map(|(label, _)| label.len() + 1).max();
    for (label, value) in rows {
        let label = format!("{:<1$}", format!("{label}:"), width.unwrap_or(0));
        let label = paint(ctx, Style::Bold, &label);
        writeln!(ctx.out, "{label}  {}", single_line(value))?;
    }
    Ok(())
}

pub fn attachment(
    ctx: &mut Context,
    client: &Client,
    attachment: &Attachment,
    show_image: bool,
    clock: Clock,
) -> Result<()> {
    let mut rows = vec![
        ("ID", attachment.id.to_string()),
        ("Filename", attachment.filename.clone()),
        ("Size", file_size(attachment.filesize)),
        ("Type", attachment.content_type.clone().unwrap_or_default()),
    ];
    if let Some(description) = attachment.description.clone().filter(|d| !d.is_empty()) {
        rows.push(("Description", description));
    }
    rows.push(("Author", name!(attachment.author, "Unknown").to_owned()));
    rows.push(("Created", clock.show(attachment.created_on.as_deref())));
    rows.push(("URL", attachment.content_url.clone().unwrap_or_default()));
    properties(ctx, &rows)?;

    if attachment.is_image() {
        writeln!(ctx.out)?;
        if show_image {
            draw(ctx, client, attachment, IMAGE_WIDTH)?;
        } else {
            image_hint(ctx, "This is an image attachment.")?;
        }
    }
    Ok(())
}

/// `view` の表示範囲。
#[derive(Clone, Copy)]
pub struct IssueView {
    pub all_comments: bool,
    pub images: bool,
}

pub fn issue(
    ctx: &mut Context,
    client: &Client,
    issue: &Issue,
    view: IssueView,
    clock: Clock,
) -> Result<()> {
    let title = format!("#{} {}", issue.id, single_line(&issue.subject));
    let title = paint(ctx, Style::Bold, &title);
    writeln!(ctx.out, "{title}\n")?;
    properties(
        ctx,
        &[
            ("Tracker", name!(issue.tracker, "Unknown").to_owned()),
            ("Status", name!(issue.status, "Unknown").to_owned()),
            ("Priority", name!(issue.priority, "Unknown").to_owned()),
            (
                "Assignee",
                name!(issue.assigned_to, "Unassigned").to_owned(),
            ),
            ("Author", name!(issue.author, "Unknown").to_owned()),
            ("Project", name!(issue.project, "No Project").to_owned()),
            ("Version", name!(issue.fixed_version, "Not set").to_owned()),
            ("Progress", format!("{}%", issue.done_ratio.unwrap_or(0))),
            (
                "Due Date",
                issue.due_date().unwrap_or("Not set").to_owned(),
            ),
            ("Created", clock.show(issue.created_on.as_deref())),
            ("Updated", clock.show(issue.updated_on.as_deref())),
        ],
    )?;

    let files = issue.attachments.as_deref().unwrap_or_default();
    let mut body = Body {
        client,
        files,
        draw_images: view.images,
        hidden_images: false,
    };
    if let Some(description) = issue
        .description
        .as_deref()
        .filter(|d| !d.trim().is_empty())
    {
        heading(ctx, "Description:")?;
        body.write(ctx, description)?;
    }
    let journals = issue.journals.as_deref().unwrap_or_default();
    let hidden_comments = history(ctx, &mut body, journals, view.all_comments, clock)?;

    if !files.is_empty() {
        heading(ctx, "Attachments:")?;
        attachments(ctx, files, clock)?;
    }
    if hidden_comments {
        writeln!(ctx.out)?;
        let hint = paint(
            ctx,
            Style::Dim,
            "Use --comments to view the full conversation",
        );
        writeln!(ctx.out, "{hint}")?;
    }
    if body.hidden_images {
        writeln!(ctx.out)?;
        image_hint(ctx, "This issue contains inline images.")?;
    }
    Ok(())
}

/// 履歴を古い順に表示し、省いたコメントがあれば `true` を返す。
/// 既定では、属性の変更と最新のコメントだけを出す。
fn history(
    ctx: &mut Context,
    body: &mut Body,
    journals: &[Journal],
    all: bool,
    clock: Clock,
) -> Result<bool> {
    let mut sorted: Vec<&Journal> = journals.iter().collect();
    sorted.sort_by(|a, b| a.created_on.cmp(&b.created_on));
    let comments = sorted.iter().filter(|j| j.comment().is_some()).count();
    let latest = sorted
        .iter()
        .rev()
        .find(|j| j.comment().is_some())
        .map(|j| j.id);
    let hidden = if all { 0 } else { comments.saturating_sub(1) };

    let shown: Vec<&Journal> = sorted
        .into_iter()
        .filter(|j| all || j.comment().is_none() || Some(j.id) == latest)
        .collect();
    if shown.is_empty() {
        return Ok(false);
    }
    heading(ctx, "History:")?;
    for (index, journal) in shown.iter().enumerate() {
        if index > 0 {
            writeln!(ctx.out)?;
        }
        let newest = !all && Some(journal.id) == latest;
        if newest && hidden > 0 {
            let plural = if hidden == 1 { "" } else { "s" };
            let line = format!("---- Not showing {hidden} comment{plural} ----");
            let line = paint(ctx, Style::Dim, &line);
            writeln!(ctx.out, "{line}\n")?;
        }
        let header = format!(
            "#{} - {} - {}",
            journal.id,
            single_line(name!(journal.user, "Unknown")),
            clock.show(journal.created_on.as_deref())
        );
        let header = paint(ctx, Style::Dim, &header);
        let badge = if newest {
            format!(" - {}", paint(ctx, Style::Yellow, "Newest comment"))
        } else {
            String::new()
        };
        writeln!(ctx.out, "{header}{badge}")?;
        for detail in journal.details.iter().filter(|d| d.property == "attr") {
            let change = format!(
                "Changed {} from '{}' to '{}'",
                detail.name,
                detail.old_value.as_deref().unwrap_or_default(),
                detail.new_value.as_deref().unwrap_or_default()
            );
            let change = paint(ctx, Style::Yellow, &single_line(&change));
            writeln!(ctx.out, "  {change}")?;
        }
        if let Some(comment) = journal.comment() {
            body.write(ctx, comment)?;
        }
    }
    Ok(hidden > 0)
}

fn heading(ctx: &mut Context, text: &str) -> Result<()> {
    let text = paint(ctx, Style::Bold, text);
    Ok(writeln!(ctx.out, "\n{text}")?)
}

fn image_hint(ctx: &mut Context, message: &str) -> Result<()> {
    let hint = format!("{message} Use --image to display it (requires a Sixel-capable terminal).");
    let hint = paint(ctx, Style::Dim, &hint);
    Ok(writeln!(ctx.out, "{hint}")?)
}

/// 説明とコメントの本文。参照された添付画像を、その行の直後に描く。
struct Body<'a> {
    client: &'a Client,
    files: &'a [Attachment],
    draw_images: bool,
    hidden_images: bool,
}

impl Body<'_> {
    fn write(&mut self, ctx: &mut Context, text: &str) -> Result<()> {
        for line in clean(text).lines() {
            let shown = if line.trim_start().starts_with('#') {
                paint(ctx, Style::Green, line)
            } else {
                line.to_owned()
            };
            writeln!(ctx.out, "  {shown}")?;
            for file in self.files.iter().filter(|file| file.is_image()) {
                let Some(width) = image_reference(line, &file.filename) else {
                    continue;
                };
                if self.draw_images {
                    draw(ctx, self.client, file, width)?;
                } else {
                    self.hidden_images = true;
                }
            }
        }
        Ok(())
    }
}

/// 行が画像 `name` を参照していれば、表示する最大幅を返す。
/// Markdown の `![](name)`、Textile の `!name!`、マクロの `{{thumbnail(name)}}` を扱う。
fn image_reference(line: &str, name: &str) -> Option<u32> {
    if name.is_empty() || !line.contains(name) {
        return None;
    }
    let mentions = |before: &str, after: &[&str]| {
        after
            .iter()
            .any(|after| line.contains(&format!("{before}{name}{after}")))
    };
    if mentions("{{thumbnail(", &[")", ","]) {
        Some(THUMBNAIL_WIDTH)
    } else if mentions("](", &[")"]) || mentions("!", &["!"]) || mentions("{{image(", &[")", ","]) {
        Some(IMAGE_WIDTH)
    } else {
        None
    }
}

/// 画像を表示する。1 枚の失敗でチケットの表示を止めないよう、警告にとどめる。
fn draw(ctx: &mut Context, client: &Client, file: &Attachment, max_width: u32) -> Result<()> {
    let mut bytes = Vec::new();
    let rendered = client
        .download(file.id)
        .and_then(|mut reader| {
            std::io::Read::read_to_end(&mut reader, &mut bytes)
                .map_err(Error::io("download failed"))
        })
        .and_then(|_| {
            sixel::render(&bytes, max_width).map_err(|error| Error::invalid(error.to_string()))
        });
    let name = single_line(&file.filename);
    match rendered {
        Ok(picture) => Ok(writeln!(ctx.out, "{picture}\n[Image: {name}]")?),
        Err(error) => ctx.warn(&format!("could not display image '{name}': {error}")),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn file_sizes_use_the_largest_fitting_unit() {
        assert_eq!(file_size(0), "0 B");
        assert_eq!(file_size(1023), "1023 B");
        assert_eq!(file_size(1536), "1.5 KB");
        assert_eq!(file_size(5 * 1024 * 1024), "5 MB");
    }

    #[test]
    fn image_references_are_recognized_in_each_markup() {
        assert_eq!(image_reference("see ![x](a.png)", "a.png"), Some(200));
        assert_eq!(image_reference("!a.png!", "a.png"), Some(200));
        assert_eq!(
            image_reference("{{thumbnail(a.png, size=50)}}", "a.png"),
            Some(100)
        );
        assert_eq!(image_reference("a.png is attached", "a.png"), None);
    }

    #[test]
    fn terminal_control_characters_are_removed() {
        assert_eq!(clean("a\x1b[31mb\u{9b}c\r\nd"), "a[31mbc\nd");
    }
}
