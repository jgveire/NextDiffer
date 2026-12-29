# NextDiffer

Windows app that shows what a branch changes compared with master/main, like the Files tab of an Azure DevOps
pull request. It reads your local clones only and never contacts Azure DevOps, apart from `git fetch origin`.

## Use

1. Start `publish\NextDiffer.exe`. It lists every repository below `C:\DEV`; choose another folder in Settings.
   New repositories show up when you open the repository list or press F5.
2. Pick a repository. The checked-out branch is compared with the point where it split from origin's default branch.
3. Click the repository or a folder in the tree for stacked diffs, or a file for only that diff.
4. Choose Side by side, Inline, Left only (old) or Right only (new) in the toolbar. New and deleted files are always
   shown in full. The app starts with the last two-sided view.
5. Use the "All changes" dropdown to see one commit, or your uncommitted changes.

| Key | Action |
|---|---|
| F1 | Show all shortcuts |
| F8 / Shift+F8 | Next / previous change |
| F9 / Shift+F9 | Next / previous file |
| Up / Down, Page Up / Page Down | Move through an open dropdown; Enter chooses, Esc closes. Down also opens a dropdown |
| F5 | Read the repository again (also happens by itself when files, commits or branches change) |

NextDiffer never changes your files, index or local branches. Fetching updates only `origin/*`.
Settings and viewed marks are stored in `%LOCALAPPDATA%\NextDiffer`. Set `NEXTDIFFER_DATA` to use another folder.

## Develop

```powershell
dotnet test tests/NextDiffer.Core.Tests
dotnet publish src/NextDiffer.App -c Release -o publish
pwsh tools/New-SampleRepository.ps1 -Folder C:\Temp\nextdiffer-sample
```

- `src/NextDiffer.Core`: git access, file tree, settings and viewed marks
- `src/NextDiffer.App`: WinUI 3 window; `Web` holds the diff pane, with Monaco 0.58.0 in `Web/monaco`
- `tools/New-SampleRepository.ps1`: generates a repository to try the app without real code
