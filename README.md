# Git-Sync

A small Windows app that keeps track of new releases on GitHub, GitLab, Codeberg and
self-hosted Forgejo / Gitea / GitLab servers, sorts the repositories you follow into
folders of your own, and downloads the releases you pick.

![Git-Sync main window](docs/screenshot.png)

## Features

- **Your own folder tree.** Create folders and subfolders in Settings (for example
  *Games › PC*) and file each repository under one. Selecting a folder lists its
  repositories and those of every folder below it.
- **Search.** The box above the list (**Ctrl+F**) narrows it to the repositories whose name
  or `owner/repo` has every word typed, inside the selected folder, or everywhere under *All*.
- **Favorites.** Tick *Favorite* in a repository's Edit window: a star follows its name in the
  list, and **Sort by** → *Favorites on top* lists the favorites first.
- **Latest / Current at a glance.** Refresh checks every repository (or only the selected
  folder) and shows the newest version next to the one you have; while it checks, the button
  turns into **Stop**. Right-click → *Refresh* checks one repository the same way. Source code is marked **SOURCE**: a release with no files of its own, a
  repository with no releases, or the full source code below. A repository that could not be
  checked shows a red ✕ with the reason; **Sort by** → *Errors on top* lists those first.
- **Download and Update.** You see a release's files before anything is downloaded and pick
  which ones; the next update pre-selects the same files. **Update All** walks through every
  repository with a newer version, one at a time. When nothing has an update, the same button
  is **Download All**, for the repositories never downloaded that offer Download: the same
  window, with Download in place of Update, where Ignore simply skips one. With *Accept source
  code updates automatically* ticked in Update All (it stays ticked), once you click Update,
  the repositories whose only update is their source code are updated without stopping;
  releases still wait for you to pick their files. **Back** returns to the repository before, as
  you left it, to pick other files while its download has not started. Once every repository
  has been gone through, *Follow the current download* (top right, remembered) keeps the one
  downloading lit and in view in the list. When the files of the version you have are all
  deleted from the disk, Refresh notices: the row offers Download again, and Update All lists
  it, marked *(deleted)*.
- **Redownload.** Right-click → *Redownload* lists the files of the version you have again,
  so a wrong pick can be fixed: tick the right file, untick the wrong one and it is deleted.
  For a repository with the full source code, it also asks whether to download that again:
  its `Source` folder goes to the Recycle Bin and is cloned anew (or, if you deleted it, is
  simply cloned).
- **Choose what is downloaded.** Settings → Files has three settings for every repository,
  and each repository's Edit window the same three for itself alone; either place is enough.
  *Download releases* (on unless unticked) downloads the release files. *Show source code with
  releases* lists each release's Source code (zip) and (tar.gz) with its other files, while its
  releases are downloaded. *Download the full source code with Git* brings the whole project
  (below); with it, a release that is only source code is left aside unless its source code is
  shown with releases.
- **Choose what is listed.** Settings → Files hides files by name, one pattern per line
  (`*.tar.gz`, `*-linux-*`); *Show All Files* brings them back for that time. Update All and
  Bulk Download also have a *Filter files* box above their files, for that window only: it
  lists just the files whose names have every word typed (`win x64`), on top of the hidden
  ones, and only ticked files it shows are downloaded. A word with `*` or `?` is a pattern
  for the whole name, as in Settings (`*.zip`, `app-v?.*`). It starts empty, and Update All empties
  it again for each repository, after Update or Ignore.
- **The full source code, kept current with Git.** *Download the full source code with Git*
  (Settings → Files for every repository, or a repository's Edit window for that one) clones
  each repository into a `Source` folder inside its own folder, and then only updates it. The
  project comes with its whole history; its submodules come with only the commit it uses,
  which is a fraction of their size. A submodule whose commit cannot be had that way is
  downloaded whole, and if its site no longer has that commit at all (deleted with its
  branch), it gets its newest commit instead and a grey ✕ in the list says so. One its site
  does not give out at all (a private repository) is left empty and the rest of the project
  downloaded, with the same ✕. Submodules linked by SSH address (`git@github.com:…`) are
  fetched over HTTPS, where the site's token applies. With it on for every repository, a
  repository's *Ignore the source code on refresh* (Edit) leaves that one's source code out,
  and a grey ✕ says so too; *Ignore releases on refresh* leaves out only its releases, and its
  source code is still checked. Refresh offers *Refresh Releases*, *Refresh Source Code* and *Refresh Everything*, for
  all repositories or the selected folder: the source code is only checked for new commits
  there, and downloaded with the repository's Download / Update button or Update All. Needs
  [Git](https://git-scm.com) installed; without it, Git-Sync asks whether to go on with the
  releases only. A clone you changed is never updated over your changes. When a project's
  history is rewritten on its site, the clone follows it, unless it has commits of your own. A file named as
  Windows does not allow (`a*.c`, `notes:1.txt`, `aux.h`), in the project or in one of its
  submodules, which stops plain Git from writing any of it, is left out of the clone
  instead, and the grey ✕ names it.
- **Automatic checks.** Settings → Automation can check every repository on its own, every
  30 minutes to 12 hours, and the source code too if you like.
- **Export and import.** Settings → Data saves your repositories and their folders to a JSON
  file, and imports such a file into another install, folder by folder: into the same folder,
  one of yours, or not at all. Repositories already in the list are skipped. Tokens are never
  exported.
- **Check Files.** Settings → Data lists the downloaded files that are no longer on disk, the
  source code folders that were deleted, versions with no files on record, and anything in the
  download folder that belongs to no repository. *Forget Missing Files* drops them from the
  records: a version with none of its files left, or none on record, is offered for download
  again, and so is a deleted source code folder.
- **Version in every file name.** Files are saved as `name (build-212).zip`, so builds that
  only differ by a hash can be told apart. The repository's `README.md` is saved beside them.
- **Keep previous versions** per repository, or let each update replace the old files. Keep
  them all, or only the last few: past that number, the oldest version's files are deleted.
  Settings → Automation → *Move previous versions to a different folder* puts them in an `Old`
  folder, so the repository's folder holds only the newest version. Only files Git-Sync
  downloaded itself are ever deleted.
- **Bulk Download.** For a repository that keeps previous versions, right-click → *Bulk
  Download* lists all its releases, newest first, each with its files: tick files from as many
  versions as you like and they are downloaded in one go. The newest goes in the repository's
  folder, the others with the previous versions (in `Old`, with that setting), and past the
  number of versions to keep, the oldest picks are skipped. The pinned version stays as it was.
- **Stay on a version.** Right-click → *Versions* lists every release on the site; pick an older
  one to stay on it. The releases already out are not offered again, but a newer one is:
  Ignore it in Update All and Git-Sync asks whether to still stay. New source code is always
  offered.
- **Delete, one or many.** Right-click → *Delete* removes a repository from the list, and
  *Bulk Delete* lists the repositories shown to tick several at once. Deleting a folder in
  Settings → Filters takes the repositories inside it along, once you confirm. Each time,
  if any of them has downloaded files, you choose whether those go to the Recycle Bin too
  or their folders stay as they are.
- **Add by link.** Drag a repository link from the browser onto the window, or press
  **Ctrl+V** with one copied. Self-hosted servers are recognised automatically.
- **Tokens and limits.** Settings → Sites takes a token per site and shows how many API
  requests are left.
- **Its own updates.** At launch, Git-Sync asks GitHub whether a newer version of itself is
  out and offers to open the releases page. *Skip update* stops the reminders until the next
  version; Settings → Automation → *Check for updates on launch* turns the check off.
- **Portable.** One self-contained `Git-Sync.exe` (no .NET install needed). Its database,
  `Git-Sync.db`, and the downloads, under `Apps\<folder path>\<repository folder>\`, live
  beside it. Renaming a repository's folder or changing its filter moves the downloads along,
  and so does renaming or moving a folder in Settings → Filters. A repository's *Folder* can
  hold subfolders (`Emulators\Ky`), even inside another repository's folder — each keeps its
  own files and its own `Old`. *Custom folder* in its Edit window puts it anywhere on disk,
  outside the download folder.
- **Download folder.** Settings → Files → *Use custom download folder* sends the downloads to
  another folder, on any drive, instead of `Apps`. Switching asks whether to move what is
  already downloaded along, or to leave it where it is.

> `Git-Sync.db` holds your tokens in plain text. Keep it private when you copy the folder.

## Building

Requires Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```
dotnet publish Git-Sync.csproj -c Release -o <output folder>
```

The output folder must be outside this folder (see `Directory.Build.props`).

## Tests

The `tests` folder holds a console test bench that compiles the same source files.

```
cd tests
dotnet run                # offline checks
dotnet run -- --online    # also queries GitHub, GitLab, Codeberg and a self-hosted Forgejo
```
