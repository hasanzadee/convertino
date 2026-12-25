# Plugin catalogue

The plugins Convertino lists under **Plugins → Browse plugins…** and `convertino plugin search`. How a plugin is made is in [docs/PLUGINS.md](../docs/PLUGINS.md).

| Folder | What is in it |
|---|---|
| `convertino/<id>/` | Plugins made by this project. The app says so. |
| `community/<id>/` | Plugins made by others. The app names the author and says they aren't the project's. |
| `packages/`, `index.json` | Made by `tools/plugins-index.py`. Don't edit them by hand. |

## Offer a plugin

1. Put its sources into `plugins/community/<id>/`. The folder has the same name as the `id` in `plugin.json`.
2. Run `python3 tools/plugins-index.py build`. It writes the package and the index, or says what is wrong.
3. Install it from the folder and try it on every system it names, also with a file called `It's [1] & ü.txt`.
4. Open a pull request with the sources, the package and the index. Say what the plugin does, which systems you tried it on and which programs it needs.

For a change, raise `version` first: a published package never changes. If someone else's plugin was merged meanwhile, merge `main`, take its `index.json` and build again.

### What it has to be

- Useful to more than a few people, and not something Convertino already does.
- Yours to give away, under a licence the script knows (MIT, BSD, Apache, MPL, GPL and a few more).
- Readable: every file is source text that a reviewer can follow in one sitting. At most 1 MB, 100 files and 1000 characters in a line.
- For petals that read `{in}`, write only `{out}`, and end with a message and a code other than 0 when something is wrong.
- Honest about what it needs. Programs in `run` are found by the script; list the ones your own scripts call under `needs`.
- Offline, unless going online is the point. Then `network` says what is sent to whom, and the app shows it.

### What is refused

- Programs, libraries, archives and anything compiled, packed, minified or encoded.
- Code that is downloaded, decoded or put together while it runs, and installing other software.
- Asking for administrator rights, switching off PowerShell's execution policy, or staying in memory after the job.
- Changing or deleting the user's files, or reading files other than the one it was given.
- Telemetry, advertising, affiliate links, crypto mining, and reading keys, passwords or browser data.
- Names that look like Convertino's own or another product's.

The script refuses what a script can see. The rest is up to the reviewer, who also reads every changed line of an update.

## Review and publishing

- A change to this folder is in every user's catalogue some minutes after it reaches `main`. Whoever can write to `main` can change the list, so protect that branch and require a review here.
- In CI, `python3 tools/plugins-index.py check --base origin/main` fails when sources, packages and index disagree, when a published version changes, or when a version or the index's serial goes back.
- To take a plugin out, delete its folder and its packages and build. The app then tells people who have it that it's no longer listed; it can't remove it from their computers.
