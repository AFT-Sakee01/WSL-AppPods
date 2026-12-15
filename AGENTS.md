# WSL-AppPods

- creator_model_exempt: Codex
- Primary model: Codex. Version source: windows/Directory.Build.props.
- README.md owns usage, prerequisites, source layout, limitations and permissions.
- Search Docs/Indexes and Docs/Interfaces before changing behavior. Maintain stable IDs and append to Docs/Maintenance/CHANGELOG.jsonl.
- Run make check in Linux. Build Windows components with windows/build.ps1 on Windows on Arm.
- Keep test fixtures separate from live profiles. Never commit credentials, device identifiers, local usernames, captures, application packages, icons or generated executables.
- Preserve rootless isolation. Do not relax a mount or grant a device as a workaround for a failed test.
