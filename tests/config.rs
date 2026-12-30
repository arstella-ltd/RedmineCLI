mod support;

use std::fs;

use support::Cli;

#[test]
fn values_round_trip_and_invalid_ones_are_rejected() {
    let cli = Cli::new();
    for (key, value) in [
        ("time_format", "utc"),
        ("output_format", "json"),
        ("page_size", "50"),
        ("default_project", "demo"),
    ] {
        let set = cli.run(&["config", "set", key, value]);
        assert_eq!(set.code, 0, "{}", set.err);
        assert_eq!(cli.run(&["config", "get", key]).out, format!("{value}\n"));
        assert!(cli.run(&["config", "list"]).out.contains(value));
    }
    for (key, value) in [
        ("time_format", "never"),
        ("page_size", "0"),
        ("current_profile", "missing"),
        ("api_key", "x"),
    ] {
        assert_eq!(cli.run(&["config", "set", key, value]).code, 1, "{key}");
    }
}

#[test]
fn csharp_settings_and_key_names_are_kept() {
    let cli = Cli::new();
    fs::create_dir_all(cli.file("")).unwrap();
    fs::write(
        cli.file("config.yml"),
        "currentProfile: work\nprofiles:\n  work:\n    name: work\n    url: https://r.example\npreferences:\n  defaultFormat: json\n  time:\n    format: absolute\n",
    )
    .unwrap();
    assert_eq!(cli.run(&["config", "get", "time.format"]).out, "absolute\n");
    assert_eq!(cli.run(&["config", "set", "pagesize", "40"]).code, 0);
    assert_eq!(cli.run(&["config", "get", "time_format"]).out, "absolute\n");
    assert_eq!(cli.run(&["config", "get", "defaultformat"]).out, "json\n");
    assert_eq!(cli.run(&["config", "get", "current_profile"]).out, "work\n");
}

#[test]
fn a_broken_file_is_reported_without_its_contents() {
    let cli = Cli::new();
    fs::create_dir_all(cli.file("")).unwrap();
    fs::write(cli.file("config.yml"), "profiles: secret-looking-value\n").unwrap();
    let output = cli.run(&["config", "list"]);
    assert_eq!(output.code, 1);
    assert!(output.err.contains("config.yml"), "{}", output.err);
    assert!(
        !output.err.contains("secret-looking-value"),
        "{}",
        output.err
    );
}
