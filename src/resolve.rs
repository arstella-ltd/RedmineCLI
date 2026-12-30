//! 名前で指定された値を Redmine の ID へ変換する。数値はそのまま ID として使う。

use crate::api::Client;
use crate::error::{Error, Result};
use crate::models::Status;

pub fn user(client: &Client, query: &str) -> Result<u32> {
    if query == "@me" {
        return client.current_user().map(|user| user.id);
    }
    by_name(
        "user",
        query,
        || client.users(None),
        |user| {
            (
                user.id,
                vec![
                    user.login.clone(),
                    user.display_name(),
                    format!("{} {}", user.lastname, user.firstname),
                ],
            )
        },
    )
}

pub fn project(client: &Client, query: &str) -> Result<u32> {
    by_name(
        "project",
        query,
        || client.projects(),
        |project| {
            (
                project.id,
                vec![project.identifier.clone(), project.name.clone()],
            )
        },
    )
}

pub fn status(client: &Client, query: &str) -> Result<u32> {
    by_name(
        "status",
        query,
        || client.statuses(),
        |status| (status.id, vec![status.name.clone()]),
    )
}

pub fn status_in(statuses: Vec<Status>, query: &str) -> Result<u32> {
    by_name(
        "status",
        query,
        || Ok(statuses),
        |status| (status.id, vec![status.name.clone()]),
    )
}

pub fn tracker(client: &Client, query: &str) -> Result<u32> {
    by_name(
        "tracker",
        query,
        || client.trackers(),
        |tracker| (tracker.id, vec![tracker.name.clone()]),
    )
}

pub fn priority(client: &Client, query: &str) -> Result<u32> {
    by_name(
        "priority",
        query,
        || client.priorities(),
        |priority| (priority.id, vec![priority.name.clone()]),
    )
}

/// 対象バージョンの名前はプロジェクトごとに決まるため、名前の場合だけ `project` を求める。
pub fn version(client: &Client, query: &str, project: impl FnOnce() -> Result<u32>) -> Result<u32> {
    by_name(
        "version",
        query,
        || client.versions(project()?),
        |version| (version.id, vec![version.name.clone()]),
    )
}

fn by_name<T>(
    kind: &str,
    query: &str,
    load: impl FnOnce() -> Result<Vec<T>>,
    describe: impl Fn(&T) -> (u32, Vec<String>),
) -> Result<u32> {
    if let Ok(id) = query.parse() {
        return Ok(id);
    }
    let wanted = query.to_lowercase();
    let mut matches: Vec<u32> = load()?
        .iter()
        .map(describe)
        .filter(|(_, names)| names.iter().any(|name| name.to_lowercase() == wanted))
        .map(|(id, _)| id)
        .collect();
    matches.dedup();
    match matches[..] {
        [id] => Ok(id),
        [] => Err(Error::invalid(format!("{kind} '{query}' not found"))),
        _ => Err(Error::invalid(format!(
            "{kind} '{query}' is ambiguous; use one of these IDs: {}",
            matches
                .iter()
                .map(u32::to_string)
                .collect::<Vec<_>>()
                .join(", ")
        ))),
    }
}
