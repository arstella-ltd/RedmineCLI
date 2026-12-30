use crate::auth;
use crate::cli::{ListCommand, UserCommand, VersionCommand};
use crate::config::Config;
use crate::context::Context;
use crate::error::Result;
use crate::output::{self, Clock};
use crate::resolve;

pub fn users(command: UserCommand, ctx: &mut Context) -> Result<i32> {
    let UserCommand::List { limit, all, json } = command;
    let config = Config::load(ctx)?;
    let users = auth::connect(ctx, &config)?.users(Some(limit as usize))?;
    if output::wants_json(json, &config) {
        output::json(ctx, &users)?;
        return Ok(0);
    }
    let clock = Clock::new(&config, false);
    if all {
        let rows = users.iter().map(|user| {
            [
                user.id.to_string(),
                user.login.clone(),
                user.display_name(),
                user.mail.clone().unwrap_or_default(),
                clock.show(user.created_on.as_deref()),
            ]
        });
        output::table(ctx, ["ID", "LOGIN", "NAME", "EMAIL", "CREATED"], rows)?;
    } else {
        let rows = users.iter().map(|user| {
            [
                user.id.to_string(),
                user.login.clone(),
                user.display_name(),
                clock.show(user.created_on.as_deref()),
            ]
        });
        output::table(ctx, ["ID", "LOGIN", "NAME", "CREATED"], rows)?;
    }
    Ok(0)
}

pub fn projects(command: ListCommand, ctx: &mut Context) -> Result<i32> {
    let ListCommand::List { json } = command;
    let config = Config::load(ctx)?;
    let projects = auth::connect(ctx, &config)?.projects()?;
    if output::wants_json(json, &config) {
        output::json(ctx, &projects)?;
        return Ok(0);
    }
    let clock = Clock::new(&config, false);
    let rows = projects.iter().map(|project| {
        [
            project.id.to_string(),
            project.identifier.clone(),
            project.name.clone(),
            project.description.clone().unwrap_or_default(),
            clock.show(project.created_on.as_deref()),
        ]
    });
    output::table(
        ctx,
        ["ID", "IDENTIFIER", "NAME", "DESCRIPTION", "CREATED"],
        rows,
    )?;
    Ok(0)
}

pub fn statuses(command: ListCommand, ctx: &mut Context) -> Result<i32> {
    let ListCommand::List { json } = command;
    let config = Config::load(ctx)?;
    let statuses = auth::connect(ctx, &config)?.statuses()?;
    if output::wants_json(json, &config) {
        output::json(ctx, &statuses)?;
        return Ok(0);
    }
    let yes_no = |value: Option<bool>| if value == Some(true) { "Yes" } else { "No" }.to_owned();
    let rows = statuses.iter().map(|status| {
        [
            status.id.to_string(),
            status.name.clone(),
            yes_no(status.is_closed),
            yes_no(status.is_default),
        ]
    });
    output::table(ctx, ["ID", "NAME", "CLOSED", "DEFAULT"], rows)?;
    Ok(0)
}

pub fn priorities(command: ListCommand, ctx: &mut Context) -> Result<i32> {
    let ListCommand::List { json } = command;
    let config = Config::load(ctx)?;
    let priorities = auth::connect(ctx, &config)?.priorities()?;
    if output::wants_json(json, &config) {
        output::json(ctx, &priorities)?;
        return Ok(0);
    }
    let rows = priorities
        .iter()
        .map(|priority| [priority.id.to_string(), priority.name.clone()]);
    output::table(ctx, ["ID", "NAME"], rows)?;
    Ok(0)
}

pub fn versions(command: VersionCommand, ctx: &mut Context) -> Result<i32> {
    let VersionCommand::List { project, json } = command;
    let config = Config::load(ctx)?;
    let client = auth::connect(ctx, &config)?;
    let versions = client.versions(resolve::project(&client, &project)?)?;
    if output::wants_json(json, &config) {
        output::json(ctx, &versions)?;
        return Ok(0);
    }
    let rows = versions.iter().map(|version| {
        [
            version.id.to_string(),
            version.name.clone(),
            version.status.clone().unwrap_or_default(),
            version.due_date.clone().unwrap_or_default(),
        ]
    });
    output::table(ctx, ["ID", "NAME", "STATUS", "DUE DATE"], rows)?;
    Ok(0)
}
