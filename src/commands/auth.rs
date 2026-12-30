use crate::api::Client;
use crate::auth::{self, ApiKey};
use crate::cli::{AuthCommand, LoginArgs};
use crate::config::{AuthStorage, BaseUrl, Config};
use crate::context::Context;
use crate::error::{Error, Result};
use crate::output;

pub fn run(command: AuthCommand, ctx: &mut Context) -> Result<i32> {
    match command {
        AuthCommand::Login(args) => login(&args, ctx),
        AuthCommand::Status => status(ctx),
        AuthCommand::Logout { profile } => logout(profile, ctx),
    }
}

fn login(args: &LoginArgs, ctx: &mut Context) -> Result<i32> {
    let mut config = Config::load(ctx)?;
    let name = args
        .profile
        .clone()
        .unwrap_or_else(|| config.current_profile().to_owned());
    if name.trim().is_empty() {
        return Err(Error::invalid("the profile name is empty"));
    }
    let saved_url = config
        .profiles
        .get(&name)
        .map(|profile| profile.url.clone())
        .filter(|url| !url.is_empty());

    let base = BaseUrl::parse(&match &args.url {
        Some(url) => url.clone(),
        None => ask_url(ctx, args.with_token, saved_url)?,
    })?;
    let key = ApiKey::parse(&if args.with_token {
        ctx.input
            .rest()
            .map_err(Error::io("could not read the API key"))?
    } else if ctx.input.interactive() {
        ctx.prompt_hidden(&format!("API key (shown at {})", base.join("my/account")))?
    } else {
        return Err(Error::invalid(
            "no terminal to ask for the API key; pass it on standard input with --with-token",
        ));
    })?;

    ctx.active_key = Some(key.clone());

    let user = Client::new(base.clone(), key.clone(), ctx.verbose).verify_login()?;
    let (storage, place) = if args.insecure_storage {
        (AuthStorage::File, "credentials.yml in plain text")
    } else {
        (AuthStorage::Keyring, "the OS keyring")
    };
    auth::store(
        ctx,
        &mut config,
        &name,
        &base,
        &key,
        storage,
        user.login.clone(),
    )?;

    output::success(
        ctx,
        &format!(
            "Logged in to {base} as {} (profile '{name}')",
            user.display_name()
        ),
    )?;
    writeln!(ctx.out, "API key stored in {place}.")?;
    if ctx.var("REDMINE_API_KEY").is_some() {
        ctx.warn("REDMINE_API_KEY is set and takes precedence over the stored API key")?;
    }
    Ok(0)
}

fn ask_url(ctx: &mut Context, stdin_is_token: bool, saved: Option<String>) -> Result<String> {
    if stdin_is_token || !ctx.input.interactive() {
        return saved.ok_or_else(|| Error::invalid("--url is required for a new profile"));
    }
    let label = match &saved {
        Some(url) => format!("Redmine server URL [{url}]"),
        None => "Redmine server URL".to_owned(),
    };
    let answer = ctx.prompt(&label)?;
    Ok(match saved {
        Some(url) if answer.is_empty() => url,
        _ => answer,
    })
}

fn status(ctx: &mut Context) -> Result<i32> {
    let config = Config::load(ctx)?;
    let session = auth::resolve(ctx, &config)?;
    let client = Client::new(session.base.clone(), session.key.clone(), ctx.verbose);
    let user = client.current_user();

    let mut rows = vec![
        ("Profile", config.current_profile().to_owned()),
        ("Server URL", session.base.to_string()),
        ("API key source", session.source.to_string()),
    ];
    if let Ok(user) = &user {
        rows.push(("User", format!("{} ({})", user.display_name(), user.login)));
        rows.push(("Connection", "ok".to_owned()));
    }
    output::properties(ctx, &rows)?;
    user.map(|_| 0)
}

fn logout(profile: Option<String>, ctx: &mut Context) -> Result<i32> {
    let config = Config::load(ctx)?;
    let name = profile.unwrap_or_else(|| config.current_profile().to_owned());
    let profile = config
        .profiles
        .get(&name)
        .ok_or_else(|| Error::invalid(format!("profile '{name}' does not exist")))?;
    if auth::forget(ctx, &name, profile)? {
        output::success(ctx, &format!("Logged out of profile '{name}'"))?;
    } else {
        writeln!(ctx.out, "No API key was stored for profile '{name}'.")?;
    }
    if ctx.var("REDMINE_API_KEY").is_some() {
        ctx.warn("REDMINE_API_KEY is still set and will be used")?;
    }
    Ok(0)
}
