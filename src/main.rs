use std::process::exit;

fn main() {
    let mut ctx = redmine_cli::context::Context::from_process();
    exit(redmine_cli::run(std::env::args_os(), &mut ctx));
}
