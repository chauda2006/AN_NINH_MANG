# FileGuard

FileGuard is a local .NET 8 file integrity monitor built for Group 6, Topic 16. Folder registrations, SHA-256 baselines, observed file states, alerts, settings, and activity history are stored in `data/fileguard.db`.

## Run

1. Install the .NET 8 SDK.
2. From this directory, run `dotnet restore` and `dotnet run`.
3. Open the local URL printed by ASP.NET Core in your browser.
4. Add a folder using the Windows folder picker or enter its full path.

FileGuard scans the selected folders and watches for file system events while the application is running. Startup and scheduled scans can be configured in Settings. The Windows folder picker is available when FileGuard runs in the signed-in desktop session. File contents are read locally to calculate SHA-256; they are not uploaded.

## Capabilities

- Register and remove monitored folders.
- Create and compare persistent SHA-256 baselines.
- List intact, modified, deleted, and newly added files.
- Review and acknowledge active alerts.
- Search files and folders, filter activity, and export CSV history.
- Configure scheduled scans, recursive monitoring, and startup scans.
- Download SQLite backups and rebuild one or all baselines.

Acknowledging a changed or new file accepts its current SHA-256 as the new baseline. Acknowledging a deleted file removes it from the baseline. Baseline reset trusts current folder contents. SHA-256 detects content changes; it does not encrypt files or prevent a process with access from changing them. `FileSystemWatcher` can coalesce events under load, so scheduled and manual full scans reconcile current state.

## Team

Group 6 · Topic 16 — FileGuard

- Châu Tiến Đạt (team lead) — 24210501011
- Võ Khánh Băng — 24210501052
- Đặng Công Danh — 24210501002
- Trần Vĩnh Thịnh — 24210501042
- Nguyễn Thanh Nhàn — 24210501026
