"""Check the staged snapshot. Never print a private path in a public CI log."""
from pathlib import PurePosixPath
from subprocess import check_output

BLOCKED = (
    ".xlsx", ".xls", ".xlsm", ".xlsb", ".ods", ".csv", ".tsv", ".ofx", ".qfx",
    ".dump", ".backup", ".bak", ".sql", ".sql.gz", ".sqlite", ".sqlite3", ".pgpass",
    ".pem", ".key", ".pfx", ".p12", ".zip", ".tar", ".tar.gz", ".7z",
)


def private_path(raw):
    path = PurePosixPath(raw.lower())
    if raw in {".env.example", "staging.env.example"}:
        return False
    return (
        path.name.endswith(BLOCKED + (".env",))
        or path.name.startswith(".env.")
        or path.name in {"id_rsa", "id_ed25519", "pgpass.conf", ".pgpass"}
        or bool(set(path.parts) & {"backups", "private", "exports", "pgdata"})
    )


if __name__ == "__main__":
    files = check_output(["git", "ls-files", "-z"]).decode("utf-8", "surrogateescape")
    count = sum(private_path(name) for name in files.split("\0") if name)
    if count:
        raise SystemExit(
            f"Found {count} restricted paths. Review git ls-files locally. "
            "Keep real data and secrets outside this repository."
        )
    print("Public file check passed.")
