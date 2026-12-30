use std::fs;
use std::path::Path;

use serde_json::json;

use crate::api::{Client, Query};
use crate::auth;
use crate::browser;
use crate::cli::{
    EditFields, IssueAttachmentCommand, IssueCloseArgs, IssueCommand, IssueCommentArgs,
    IssueCreateArgs, IssueEditArgs, IssueListArgs, IssueViewArgs,
};
use crate::commands::attachment::{self, Existing};
use crate::config::Config;
use crate::context::Context;
use crate::error::{Error, Result};
use crate::models::{Attachment, Issue, IssueUpdate, NewIssue, Patch};
use crate::output::{self, Clock, IssueView};
use crate::resolve;

const DEFAULT_LIMIT: u32 = 30;

pub fn run(command: IssueCommand, ctx: &mut Context) -> Result<i32> {
    let config = Config::load(ctx)?;
    match command {
        IssueCommand::List(args) => list(&args, &config, ctx),
        IssueCommand::View(args) => view(&args, &config, ctx),
        IssueCommand::Create(args) => create(args, &config, ctx),
        IssueCommand::Edit(args) => edit(args, &config, ctx),
        IssueCommand::Comment(args) => comment(args, &config, ctx),
        IssueCommand::Close(args) => close(args, &config, ctx),
        IssueCommand::Attachment { command } => match command {
            IssueAttachmentCommand::List { id, json } => list_attachments(id, json, &config, ctx),
            IssueAttachmentCommand::Download { id, all, output } => {
                download_attachments(id, all, output.as_deref(), &config, ctx)
            }
        },
    }
}

fn list(args: &IssueListArgs, config: &Config, ctx: &mut Context) -> Result<i32> {
    let client = auth::connect(ctx, config)?;
    let limit = args.limit.or(config.page_size).unwrap_or(DEFAULT_LIMIT);
    let project = args
        .project
        .as_deref()
        .map(|project| resolve::project(&client, project))
        .transpose()?;
    let mut filter = list_filter(args, project, &client)?;

    if args.web {
        let url = list_url(args, &filter, limit, &client);
        return browser::open(ctx, "issues", &url);
    }
    if let Some(text) = &args.search {
        // 検索 API は担当者などで絞り込めないため、見つかった ID を一覧 API の条件に加える。
        let open_only = args.status.as_deref().is_some_and(is_open);
        let hits = client.search_issues(text, project, open_only)?;
        if hits.truncated {
            ctx.warn(&format!(
                "the search matched too many issues; only the first {} were considered",
                hits.ids.len()
            ))?;
        }
        let ids: Vec<String> = hits.ids.iter().map(u32::to_string).collect();
        if ids.is_empty() {
            return show_list(&[], args, config, ctx);
        }
        filter.push(("issue_id", ids.join(",")));
    }
    let issues = client.issues(&filter, limit as usize, args.offset as usize)?;
    show_list(&issues, args, config, ctx)
}

fn show_list(
    issues: &[Issue],
    args: &IssueListArgs,
    config: &Config,
    ctx: &mut Context,
) -> Result<i32> {
    if output::wants_json(args.json, config) {
        output::json(ctx, &issues)?;
    } else {
        output::issues(ctx, issues, Clock::new(config, args.absolute_time))?;
    }
    Ok(0)
}

fn is_open(status: &str) -> bool {
    status.eq_ignore_ascii_case("open")
}

fn list_filter(args: &IssueListArgs, project: Option<u32>, client: &Client) -> Result<Query> {
    // `me` は Redmine の一覧 API が解釈する値で、利用者の ID を調べる必要がない。
    let user = |query: &str| match query {
        "@me" => Ok("me".to_owned()),
        query => resolve::user(client, query).map(|id| id.to_string()),
    };
    let status = match args.status.as_deref() {
        // 検索では完了したチケットも対象にする。
        None if args.search.is_some() => "*".to_owned(),
        None => "open".to_owned(),
        Some(status) => match status.to_lowercase().as_str() {
            "all" => "*".to_owned(),
            keyword @ ("open" | "closed") => keyword.to_owned(),
            _ => resolve::status(client, status)?.to_string(),
        },
    };

    let mut filter: Query = vec![("status_id", status)];
    if let Some(id) = project {
        filter.push(("project_id", id.to_string()));
    }
    if let Some(assignee) = &args.assignee {
        filter.push(("assigned_to_id", user(assignee)?));
    }
    if let Some(author) = &args.author {
        filter.push(("author_id", user(author)?));
    }
    if let Some(priority) = &args.priority {
        let id = resolve::priority(client, priority)?;
        filter.push(("priority_id", id.to_string()));
    }
    if let Some(version) = &args.version {
        let id = resolve::version(client, version, || {
            project.ok_or_else(|| Error::invalid("a version name requires --project"))
        })?;
        filter.push(("fixed_version_id", id.to_string()));
    }
    if let Some(sort) = &args.sort {
        filter.push(("sort", sort.clone()));
    }
    Ok(filter)
}

fn list_url(args: &IssueListArgs, filter: &Query, limit: u32, client: &Client) -> url::Url {
    if let Some(text) = &args.search {
        let project = filter.iter().find(|(name, _)| *name == "project_id");
        let mut url = client.base().join(&match project {
            Some((_, id)) => format!("projects/{id}/search"),
            None => "search".to_owned(),
        });
        url.query_pairs_mut()
            .append_pair("q", text)
            .append_pair("issues", "1");
        if args.status.as_deref().is_some_and(is_open) {
            url.query_pairs_mut().append_pair("open_issues", "1");
        }
        return url;
    }
    let mut url = client.base().join("issues");
    url.query_pairs_mut().append_pair("set_filter", "1");
    for (name, value) in filter {
        // 画面の URL は、一覧 API と違って状態の絞り込みを演算子 1 文字で表す。
        let value = match (*name, value.as_str()) {
            ("status_id", "open") => "o",
            ("status_id", "closed") => "c",
            (_, value) => value,
        };
        url.query_pairs_mut().append_pair(name, value);
    }
    url.query_pairs_mut()
        .append_pair("per_page", &limit.to_string());
    if args.offset > 0 {
        let page = args.offset / limit + 1;
        url.query_pairs_mut().append_pair("page", &page.to_string());
    }
    url
}

fn view(args: &IssueViewArgs, config: &Config, ctx: &mut Context) -> Result<i32> {
    if args.web {
        let url = auth::server_url(ctx, config)?.join(&format!("issues/{}", args.id));
        return browser::open(ctx, "issue", &url);
    }
    let client = auth::connect(ctx, config)?;
    let issue = client.issue(args.id, true)?;
    if output::wants_json(args.json, config) {
        output::json(ctx, &issue)?;
    } else {
        let view = IssueView {
            all_comments: args.comments,
            images: args.image,
        };
        let clock = Clock::new(config, args.absolute_time);
        output::issue(ctx, &client, &issue, view, clock)?;
    }
    Ok(0)
}

fn create(mut args: IssueCreateArgs, config: &Config, ctx: &mut Context) -> Result<i32> {
    let client = auth::connect(ctx, config)?;
    if args.web {
        let path = match &args.project {
            Some(project) => format!(
                "projects/{}/issues/new",
                resolve::project(&client, project)?
            ),
            None => "issues/new".to_owned(),
        };
        return browser::open(ctx, "new issue page", &client.base().join(&path));
    }
    if ctx.input.interactive() && (args.project.is_none() || args.subject.is_none()) {
        ask_new_issue(&mut args, ctx)?;
    }
    let project = args
        .project
        .ok_or_else(|| Error::invalid("--project is required"))?;
    let subject = args
        .subject
        .filter(|subject| !subject.trim().is_empty())
        .ok_or_else(|| Error::invalid("--subject is required"))?;

    let given = |value: Option<String>| value.filter(|value| !value.is_empty());
    let project_id = resolve::project(&client, &project)?;
    let issue = client.create_issue(&NewIssue {
        project_id,
        subject,
        description: args.description,
        tracker_id: given(args.tracker)
            .map(|tracker| resolve::tracker(&client, &tracker))
            .transpose()?,
        priority_id: given(args.priority)
            .map(|priority| resolve::priority(&client, &priority))
            .transpose()?,
        assigned_to_id: given(args.assignee)
            .map(|assignee| resolve::user(&client, &assignee))
            .transpose()?,
        fixed_version_id: given(args.version)
            .map(|version| resolve::version(&client, &version, || Ok(project_id)))
            .transpose()?,
    })?;

    if output::wants_json(args.json, config) {
        output::json(ctx, &issue)?;
    } else {
        output::success(
            ctx,
            &format!("Issue #{} created: {}", issue.id, issue.subject),
        )?;
        output::issue_link(ctx, &client, issue.id)?;
    }
    Ok(0)
}

fn ask_new_issue(args: &mut IssueCreateArgs, ctx: &mut Context) -> Result<()> {
    for (value, label) in [
        (&mut args.project, "Project (name, identifier, or ID)"),
        (&mut args.subject, "Subject"),
        (&mut args.description, "Description (optional)"),
        (&mut args.assignee, "Assignee (optional, @me for yourself)"),
    ] {
        if value.is_none() {
            let answer = ctx.prompt(label)?;
            *value = (!answer.is_empty()).then_some(answer);
        }
    }
    Ok(())
}

fn edit(mut args: IssueEditArgs, config: &Config, ctx: &mut Context) -> Result<i32> {
    if args.web {
        let url = auth::server_url(ctx, config)?.join(&format!("issues/{}/edit", args.id));
        return browser::open(ctx, "issue edit page", &url);
    }
    let client = auth::connect(ctx, config)?;
    let mut update = build_update(args.id, &args.fields, args.notes.take(), &client, ctx)?;
    if update == IssueUpdate::default() {
        if !ctx.input.interactive() {
            return Err(Error::invalid(
                "nothing to update; specify at least one option",
            ));
        }
        let fields = ask_changes(args.id, &client, ctx)?;
        update = build_update(args.id, &fields, None, &client, ctx)?;
        if update == IssueUpdate::default() {
            writeln!(ctx.out, "No changes to save.")?;
            return Ok(0);
        }
    }

    client.update_issue(args.id, &update)?;
    let issue = client.issue(args.id, false)?;
    warn_if_status_kept(&issue, update.status_id, ctx)?;
    if output::wants_json(args.json, config) {
        output::json(ctx, &issue)?;
    } else {
        output::success(
            ctx,
            &format!("Issue #{} updated: {}", issue.id, issue.subject),
        )?;
        output::issue_link(ctx, &client, issue.id)?;
    }
    Ok(0)
}

fn ask_changes(id: u32, client: &Client, ctx: &mut Context) -> Result<EditFields> {
    let issue = client.issue(id, false)?;
    writeln!(
        ctx.err,
        "Editing issue #{id}: {}",
        output::clean(&issue.subject)
    )?;
    writeln!(ctx.err, "Press Enter to keep the current value.")?;
    let status = issue.status.map_or(String::new(), |status| status.name);
    let assignee = issue
        .assigned_to
        .map_or("none".to_owned(), |user| user.name);
    let progress = issue.done_ratio.unwrap_or(0);

    let mut ask = |label: String| -> Result<Option<String>> {
        let answer = ctx.prompt(&output::clean(&label))?;
        Ok((!answer.is_empty()).then_some(answer))
    };
    let status = ask(format!("Status [{status}]"))?;
    let mut assignee = ask(format!("Assignee, '-' to remove [{assignee}]"))?;
    let remove_assignee = assignee.take_if(|answer| answer == "-").is_some();
    let done_ratio = ask(format!("Progress 0-100 [{progress}]"))?
        .map(|answer| {
            answer
                .parse()
                .ok()
                .filter(|ratio| *ratio <= 100)
                .ok_or_else(|| Error::invalid("progress must be a number between 0 and 100"))
        })
        .transpose()?;
    Ok(EditFields {
        status,
        assignee,
        remove_assignee,
        done_ratio,
        ..Default::default()
    })
}

fn comment(args: IssueCommentArgs, config: &Config, ctx: &mut Context) -> Result<i32> {
    let client = auth::connect(ctx, config)?;
    let update = build_update(args.id, &args.fields, args.message, &client, ctx)?;
    if update == IssueUpdate::default() {
        return Err(Error::invalid("no comment was given; use --message"));
    }
    client.update_issue(args.id, &update)?;
    let action = if update.notes.is_some() {
        "Comment added to"
    } else {
        "Updated"
    };
    output::success(ctx, &format!("{action} issue #{}", args.id))?;
    output::issue_link(ctx, &client, args.id)?;
    Ok(0)
}

/// 指定された項目だけを含む更新内容を作る。空文字は、消せる項目では「消す」を表す。
fn build_update(
    id: u32,
    fields: &EditFields,
    notes: Option<String>,
    client: &Client,
    ctx: &mut Context,
) -> Result<IssueUpdate> {
    if fields.subject.as_deref().is_some_and(is_blank) {
        return Err(Error::invalid("the subject cannot be empty"));
    }
    if notes.as_deref().is_some_and(is_blank) {
        return Err(Error::invalid("the comment is empty"));
    }
    let description = match &fields.description_file {
        Some(path) => Some(read_description(path, ctx)?),
        None => fields.description.clone(),
    };
    Ok(IssueUpdate {
        subject: fields.subject.clone(),
        description: patch(description.as_deref(), |text| Ok(text.to_owned()))?,
        status_id: fields
            .status
            .as_deref()
            .map(|status| resolve::status(client, status))
            .transpose()?,
        priority_id: fields
            .priority
            .as_deref()
            .map(|priority| resolve::priority(client, priority))
            .transpose()?,
        assigned_to_id: if fields.remove_assignee {
            Patch::Clear
        } else {
            patch(fields.assignee.as_deref(), |user| {
                resolve::user(client, user)
            })?
        },
        fixed_version_id: patch(fields.version.as_deref(), |version| {
            resolve::version(client, version, || {
                client
                    .issue(id, false)?
                    .project
                    .map(|project| project.id)
                    .ok_or_else(|| Error::invalid(format!("issue #{id} has no visible project")))
            })
        })?,
        done_ratio: fields.done_ratio,
        notes,
    })
}

fn is_blank(text: &str) -> bool {
    text.trim().is_empty()
}

fn patch<T>(value: Option<&str>, set: impl FnOnce(&str) -> Result<T>) -> Result<Patch<T>> {
    match value {
        None => Ok(Patch::Unchanged),
        Some("") => Ok(Patch::Clear),
        Some(value) => set(value).map(Patch::Set),
    }
}

fn read_description(path: &Path, ctx: &mut Context) -> Result<String> {
    if path == Path::new("-") {
        ctx.input.rest()
    } else {
        fs::read_to_string(path)
    }
    .map_err(Error::io(format!(
        "could not read the description from '{}'",
        path.display()
    )))
}

/// Redmine は、ワークフローが許さない状態の変更を成功の応答のまま無視する。
fn warn_if_status_kept(issue: &Issue, wanted: Option<u32>, ctx: &mut Context) -> Result<()> {
    if let (Some(wanted), Some(status)) = (wanted, &issue.status)
        && status.id != wanted
    {
        ctx.warn(&format!(
            "issue #{} is still '{}'; the workflow may not allow this status change",
            issue.id,
            output::clean(&status.name)
        ))?;
    }
    Ok(())
}

fn close(args: IssueCloseArgs, config: &Config, ctx: &mut Context) -> Result<i32> {
    if args.comment.as_deref().is_some_and(is_blank) {
        return Err(Error::invalid("the comment is empty"));
    }
    let client = auth::connect(ctx, config)?;
    let statuses = client.statuses()?;
    let status_id = match &args.status {
        Some(status) => resolve::status_in(statuses, status)?,
        None => {
            statuses
                .iter()
                .find(|status| status.is_closed == Some(true))
                .ok_or_else(|| Error::invalid("the server has no closed status; use --status"))?
                .id
        }
    };
    let update = IssueUpdate {
        status_id: Some(status_id),
        done_ratio: Some(args.done_ratio),
        notes: args.comment,
        ..Default::default()
    };

    let json = output::wants_json(args.json, config);
    let mut closed = Vec::new();
    let mut errors = Vec::new();
    for id in args.ids {
        match close_one(id, &update, &client, ctx) {
            Ok(issue) => {
                if !json {
                    output::success(ctx, &format!("Issue #{id} closed: {}", issue.subject))?;
                    output::issue_link(ctx, &client, id)?;
                }
                closed.push(json!({
                    "id": issue.id,
                    "subject": issue.subject,
                    "status": issue.status.map(|status| status.name),
                    "done_ratio": issue.done_ratio,
                }));
            }
            // 出力先が閉じた場合は、残りを処理しても結果を伝えられない。
            Err(error @ Error::Output(_)) => return Err(error),
            Err(error) => {
                let message = ctx.diagnostic(&error.to_string());
                writeln!(ctx.err, "Error: could not close issue #{id}: {message}")?;
                errors.push(json!({ "id": id, "error": message }));
            }
        }
    }
    let failed = !errors.is_empty();
    if json {
        output::json(ctx, &json!({ "closed": closed, "errors": errors }))?;
    }
    Ok(i32::from(failed))
}

fn close_one(id: u32, update: &IssueUpdate, client: &Client, ctx: &mut Context) -> Result<Issue> {
    let current = client.issue(id, false)?;
    if let Some(status) = &current.status
        && status.is_closed == Some(true)
    {
        ctx.warn(&format!(
            "issue #{id} is already closed ({}); it was left unchanged",
            output::clean(&status.name)
        ))?;
        return Ok(current);
    }
    client.update_issue(id, update)?;
    let issue = client.issue(id, false)?;
    warn_if_status_kept(&issue, update.status_id, ctx)?;
    Ok(issue)
}

fn list_attachments(id: u32, json: bool, config: &Config, ctx: &mut Context) -> Result<i32> {
    let issue = auth::connect(ctx, config)?.issue(id, false)?;
    let attachments = issue.attachments.unwrap_or_default();
    if output::wants_json(json, config) {
        output::json(ctx, &attachments)?;
    } else if attachments.is_empty() {
        writeln!(ctx.out, "No attachments found for issue #{id}.")?;
    } else {
        output::attachments(ctx, &attachments, Clock::new(config, false))?;
    }
    Ok(0)
}

fn download_attachments(
    id: u32,
    all: bool,
    directory: Option<&Path>,
    config: &Config,
    ctx: &mut Context,
) -> Result<i32> {
    let client = auth::connect(ctx, config)?;
    let mut attachments = client.issue(id, false)?.attachments.unwrap_or_default();
    if attachments.is_empty() {
        writeln!(ctx.out, "No attachments found for issue #{id}.")?;
        return Ok(0);
    }
    if !all && ctx.input.interactive() {
        attachments = choose(attachments, ctx)?;
    }

    let mut failed = false;
    for file in &attachments {
        match attachment::download(&client, file, directory, Existing::Rename) {
            Ok(path) => output::success(ctx, &format!("Downloaded to: {}", path.display()))?,
            Err(error) => {
                failed = true;
                let message = ctx.diagnostic(&error.to_string());
                writeln!(ctx.err, "Error: attachment #{}: {message}", file.id)?;
            }
        }
    }
    Ok(i32::from(failed))
}

fn choose(attachments: Vec<Attachment>, ctx: &mut Context) -> Result<Vec<Attachment>> {
    for file in &attachments {
        writeln!(
            ctx.err,
            "{:>8}  {} ({})",
            file.id,
            output::clean(&file.filename),
            output::file_size(file.filesize)
        )?;
    }
    let answer = ctx.prompt("Attachment IDs to download, separated by spaces (Enter for all)")?;
    if answer.is_empty() {
        return Ok(attachments);
    }
    let wanted: Vec<&str> = answer
        .split([' ', ','])
        .filter(|id| !id.is_empty())
        .collect();
    if let Some(unknown) = wanted
        .iter()
        .find(|id| !attachments.iter().any(|file| file.id.to_string() == **id))
    {
        return Err(Error::invalid(format!(
            "'{unknown}' is not an attachment of this issue"
        )));
    }
    Ok(attachments
        .into_iter()
        .filter(|file| wanted.contains(&file.id.to_string().as_str()))
        .collect())
}
