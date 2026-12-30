use std::ffi::OsString;
use std::path::PathBuf;

use clap::{Args, Parser, Subcommand};

#[derive(Parser)]
#[command(
    name = "redmine",
    version,
    about = "A GitHub CLI-like tool for managing Redmine tickets",
    after_help = "Unknown commands run the matching 'redmine-<name>' extension."
)]
pub struct Cli {
    /// Show HTTP requests and detailed error information
    #[arg(long, global = true)]
    pub verbose: bool,
    /// Show license information
    #[arg(long)]
    pub license: bool,
    #[command(subcommand)]
    pub command: Option<Command>,
}

#[derive(Subcommand)]
pub enum Command {
    /// Authenticate with a Redmine server
    Auth {
        #[command(subcommand)]
        command: AuthCommand,
    },
    /// Manage Redmine issues
    Issue {
        #[command(subcommand)]
        command: IssueCommand,
    },
    /// Manage attachments
    Attachment {
        #[command(subcommand)]
        command: AttachmentCommand,
    },
    /// Manage configuration (lists all values by default)
    Config {
        #[command(subcommand)]
        command: Option<ConfigCommand>,
    },
    /// Manage users
    User {
        #[command(subcommand)]
        command: UserCommand,
    },
    /// Manage projects
    Project {
        #[command(subcommand)]
        command: ListCommand,
    },
    /// Manage issue statuses
    Status {
        #[command(subcommand)]
        command: ListCommand,
    },
    /// Manage priorities
    Priority {
        #[command(subcommand)]
        command: ListCommand,
    },
    /// Manage project versions
    Version {
        #[command(subcommand)]
        command: VersionCommand,
    },
    /// Print an LLM-friendly command reference
    Llms,
    #[command(external_subcommand)]
    External(Vec<OsString>),
}

#[derive(Subcommand)]
pub enum AuthCommand {
    /// Verify an API key and store it in the OS keyring
    Login(LoginArgs),
    /// Show the active profile and verify its API key
    Status,
    /// Remove the stored API key of a profile
    Logout {
        /// Profile name (default: the active profile)
        #[arg(long)]
        profile: Option<String>,
    },
}

#[derive(Args)]
pub struct LoginArgs {
    /// Redmine server URL, including any subpath
    #[arg(long)]
    pub url: Option<String>,
    /// Profile name (default: the active profile)
    #[arg(long)]
    pub profile: Option<String>,
    /// Read the API key from standard input
    #[arg(long)]
    pub with_token: bool,
    /// Store the API key in plain text in credentials.yml instead of the OS keyring
    #[arg(long)]
    pub insecure_storage: bool,
}

#[derive(Subcommand)]
pub enum IssueCommand {
    /// List issues with optional filters
    #[command(visible_alias = "ls")]
    List(IssueListArgs),
    /// View issue details
    View(IssueViewArgs),
    /// Create a new issue
    Create(IssueCreateArgs),
    /// Edit an existing issue
    Edit(IssueEditArgs),
    /// Add a comment to an issue, optionally updating its attributes
    Comment(IssueCommentArgs),
    /// Close one or more issues
    Close(IssueCloseArgs),
    /// Manage issue attachments
    Attachment {
        #[command(subcommand)]
        command: IssueAttachmentCommand,
    },
}

#[derive(Args)]
pub struct IssueListArgs {
    /// Filter by assignee (name, login, ID, or @me)
    #[arg(short, long)]
    pub assignee: Option<String>,
    /// Filter by status (open, closed, all, name, or ID)
    #[arg(short, long)]
    pub status: Option<String>,
    /// Filter by project (name, identifier, or ID)
    #[arg(short, long)]
    pub project: Option<String>,
    /// Filter by priority (name or ID)
    #[arg(long)]
    pub priority: Option<String>,
    /// Filter by author (name, login, ID, or @me)
    #[arg(long)]
    pub author: Option<String>,
    /// Filter by target version (ID, or name with --project)
    #[arg(long, visible_alias = "target-version")]
    pub version: Option<String>,
    /// Search in issue titles and descriptions
    #[arg(short = 'q', long)]
    pub search: Option<String>,
    /// Sort by fields (e.g. updated_on:desc or priority:desc,id)
    #[arg(long, value_parser = parse_sort)]
    pub sort: Option<String>,
    /// Limit the number of results (default: page_size setting, or 30)
    #[arg(short = 'L', long, value_parser = clap::value_parser!(u32).range(1..))]
    pub limit: Option<u32>,
    /// Skip this many results
    #[arg(long, default_value_t = 0)]
    pub offset: u32,
    /// Show absolute times instead of relative times
    #[arg(long)]
    pub absolute_time: bool,
    /// Output in JSON format
    #[arg(long)]
    pub json: bool,
    /// Open the list in a web browser
    #[arg(short, long)]
    pub web: bool,
}

#[derive(Args)]
pub struct IssueViewArgs {
    /// Issue ID
    pub id: u32,
    /// Show all comments (default: only the latest comment)
    #[arg(short, long)]
    pub comments: bool,
    /// Show inline images using the Sixel protocol
    #[arg(long)]
    pub image: bool,
    /// Show absolute times instead of relative times
    #[arg(long)]
    pub absolute_time: bool,
    /// Output in JSON format
    #[arg(long)]
    pub json: bool,
    /// Open the issue in a web browser
    #[arg(short, long)]
    pub web: bool,
}

#[derive(Args)]
pub struct IssueCreateArgs {
    /// Project (name, identifier, or ID)
    #[arg(short, long)]
    pub project: Option<String>,
    /// Issue subject
    #[arg(short = 't', long, visible_alias = "title")]
    pub subject: Option<String>,
    /// Issue description
    #[arg(short, long)]
    pub description: Option<String>,
    /// Tracker (name or ID)
    #[arg(long)]
    pub tracker: Option<String>,
    /// Priority (name or ID)
    #[arg(long)]
    pub priority: Option<String>,
    /// Assignee (name, login, ID, or @me)
    #[arg(short, long)]
    pub assignee: Option<String>,
    /// Target version (name or ID)
    #[arg(long, visible_alias = "target-version")]
    pub version: Option<String>,
    /// Output in JSON format
    #[arg(long)]
    pub json: bool,
    /// Open the new issue page in a web browser
    #[arg(short, long)]
    pub web: bool,
}

/// `edit` と `comment` で変更できる項目。
#[derive(Args, Default)]
pub struct EditFields {
    /// New subject
    #[arg(short = 't', long, visible_alias = "title")]
    pub subject: Option<String>,
    /// New description (an empty string clears it)
    #[arg(short, long)]
    pub description: Option<String>,
    /// Read the description from a file ('-' for standard input)
    #[arg(short = 'D', long, conflicts_with = "description")]
    pub description_file: Option<PathBuf>,
    /// New status (name or ID)
    #[arg(short, long)]
    pub status: Option<String>,
    /// New priority (name or ID)
    #[arg(long)]
    pub priority: Option<String>,
    /// New assignee (name, login, ID, or @me; an empty string clears it)
    #[arg(short, long, visible_alias = "add-assignee")]
    pub assignee: Option<String>,
    /// Remove the assignee
    #[arg(long, conflicts_with = "assignee")]
    pub remove_assignee: bool,
    /// Progress percentage (0-100)
    #[arg(long, value_parser = clap::value_parser!(u8).range(0..=100))]
    pub done_ratio: Option<u8>,
    /// New target version (name or ID; an empty string clears it)
    #[arg(long, visible_alias = "target-version")]
    pub version: Option<String>,
}

#[derive(Args)]
pub struct IssueEditArgs {
    /// Issue ID
    pub id: u32,
    #[command(flatten)]
    pub fields: EditFields,
    /// Comment to add with the change
    #[arg(long)]
    pub notes: Option<String>,
    /// Output the updated issue in JSON format
    #[arg(long)]
    pub json: bool,
    /// Open the edit page in a web browser
    #[arg(short, long)]
    pub web: bool,
}

#[derive(Args)]
pub struct IssueCommentArgs {
    /// Issue ID
    pub id: u32,
    /// Comment text
    #[arg(short, long)]
    pub message: Option<String>,
    #[command(flatten)]
    pub fields: EditFields,
}

#[derive(Args)]
pub struct IssueCloseArgs {
    /// Issue IDs
    #[arg(required = true)]
    pub ids: Vec<u32>,
    /// Comment to add when closing
    #[arg(short = 'm', long, visible_alias = "message")]
    pub comment: Option<String>,
    /// Status to use (default: the first closed status)
    #[arg(short, long)]
    pub status: Option<String>,
    /// Progress percentage (0-100)
    #[arg(short, long, default_value_t = 100, value_parser = clap::value_parser!(u8).range(0..=100))]
    pub done_ratio: u8,
    /// Output in JSON format
    #[arg(long)]
    pub json: bool,
}

#[derive(Subcommand)]
pub enum IssueAttachmentCommand {
    /// List attachments of an issue
    #[command(visible_alias = "ls")]
    List {
        /// Issue ID
        id: u32,
        /// Output in JSON format
        #[arg(long)]
        json: bool,
    },
    /// Download attachments of an issue
    Download {
        /// Issue ID
        id: u32,
        /// Download all attachments without asking
        #[arg(long)]
        all: bool,
        /// Output directory (default: current directory)
        #[arg(short, long)]
        output: Option<PathBuf>,
    },
}

#[derive(Subcommand)]
pub enum AttachmentCommand {
    /// Download an attachment
    Download {
        /// Attachment ID
        id: u32,
        /// Output directory (default: current directory)
        #[arg(short, long)]
        output: Option<PathBuf>,
        /// Overwrite an existing file
        #[arg(short, long)]
        force: bool,
    },
    /// View attachment metadata
    View {
        /// Attachment ID
        id: u32,
        /// Show an image preview using the Sixel protocol
        #[arg(long)]
        image: bool,
        /// Output in JSON format
        #[arg(long)]
        json: bool,
    },
}

#[derive(Subcommand)]
pub enum ConfigCommand {
    /// Set a configuration value
    Set {
        /// time_format, output_format, page_size, default_project, or current_profile
        key: String,
        /// New value
        value: String,
    },
    /// Get a configuration value
    Get {
        /// time_format, output_format, page_size, default_project, or current_profile
        key: String,
    },
    /// List all configuration values
    #[command(visible_alias = "ls")]
    List,
}

#[derive(Subcommand)]
pub enum UserCommand {
    /// List users (requires administrator permission)
    #[command(visible_alias = "ls")]
    List {
        /// Limit the number of users
        #[arg(short = 'L', long, default_value_t = 30, value_parser = clap::value_parser!(u32).range(1..))]
        limit: u32,
        /// Show email addresses
        #[arg(short, long)]
        all: bool,
        /// Output in JSON format
        #[arg(long)]
        json: bool,
    },
}

#[derive(Subcommand)]
pub enum ListCommand {
    /// List all entries
    #[command(visible_alias = "ls")]
    List {
        /// Output in JSON format
        #[arg(long)]
        json: bool,
    },
}

#[derive(Subcommand)]
pub enum VersionCommand {
    /// List the versions of a project
    #[command(visible_alias = "ls")]
    List {
        /// Project (name, identifier, or ID)
        #[arg(short, long)]
        project: String,
        /// Output in JSON format
        #[arg(long)]
        json: bool,
    },
}

const SORT_FIELDS: [&str; 13] = [
    "id",
    "subject",
    "status",
    "priority",
    "author",
    "assigned_to",
    "updated_on",
    "created_on",
    "start_date",
    "due_date",
    "done_ratio",
    "category",
    "fixed_version",
];

fn parse_sort(input: &str) -> Result<String, String> {
    let fields: Vec<&str> = input.split(',').map(str::trim).collect();
    for field in &fields {
        let (name, direction) = field.split_once(':').unwrap_or((field, "asc"));
        if !SORT_FIELDS.contains(&name) {
            return Err(format!(
                "unknown sort field '{name}'; valid fields: {}",
                SORT_FIELDS.join(", ")
            ));
        }
        if !matches!(direction, "asc" | "desc") {
            return Err(format!(
                "sort direction must be asc or desc, not '{direction}'"
            ));
        }
    }
    Ok(fields.join(","))
}

#[cfg(test)]
mod tests {
    use clap::CommandFactory;

    use super::*;

    #[test]
    fn command_definition_is_consistent() {
        Cli::command().debug_assert();
    }

    #[test]
    fn sort_accepts_multiple_fields_and_rejects_unknown_ones() {
        assert_eq!(parse_sort("priority:desc, id").unwrap(), "priority:desc,id");
        assert!(parse_sort("nope").is_err());
        assert!(parse_sort("id:down").is_err());
    }
}
