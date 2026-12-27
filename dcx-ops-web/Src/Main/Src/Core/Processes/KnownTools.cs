namespace Main.Core.Processes;

public static class KnownTools
{
    private static readonly string[] MysqlDirs =
    [
        "/opt/homebrew/opt/mysql-client/bin", "/opt/homebrew/opt/mysql-client@*/bin", "/opt/homebrew/opt/mysql@*/bin",
        "/usr/local/opt/mysql-client/bin", "/usr/local/mysql/bin",
        @"C:\Program Files\MySQL\MySQL Server *\bin", @"C:\Program Files\MySQL\MySQL Workbench *",
    ];

    private const string MysqlHint =
        "Mac: brew install mysql-client. Linux: apt install mysql-client. Windows: MySQL installer. Not needed when only containers are used.";

    private static readonly string[] OpenSshDirs = [@"C:\Windows\System32\OpenSSH", @"C:\Program Files\Git\usr\bin"];

    public static readonly IReadOnlyList<ToolDefinition> All =
    [
        new("ssh", "Remote hosts: logs, scripts, builds, databases",
            "Part of macOS and Linux. Windows: Settings, Optional features, OpenSSH Client.", ["-V"], OpenSshDirs),
        new("ssh-keygen", "Creating the app's own ssh key", "Comes with ssh.", [], OpenSshDirs),
        new("docker", "Containers: logs, start and stop, databases", "Install Docker Desktop (or docker-ce on Linux).", ["--version"],
            ["/usr/local/bin", "/opt/homebrew/bin", "~/.docker/bin", @"C:\Program Files\Docker\Docker\resources\bin"]),
        new("bash", "Project scripts", "Windows: install Git for Windows (Git Bash).", ["--version"],
            [@"C:\Program Files\Git\bin", @"~\AppData\Local\Programs\Git\bin"]),
        new("mysqldump", "Database dumps with mode \"direct\"", MysqlHint, ["--version"], MysqlDirs),
        new("mysql", "Database restores with mode \"direct\"", MysqlHint, ["--version"], MysqlDirs),
    ];
}
