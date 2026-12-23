# Plugins

A plugin adds petals that run a program of their own. It is a folder (or a `.zip` of one) with a `plugin.json` and whatever files the program needs. Convertino has no plugin store and never downloads plugins: you pick the file yourself.

> [!WARNING]
> A plugin is somebody else's program and runs with your rights. It can read, change and send any file you can, and Convertino can't check it or fence it in. Install one only if you trust whoever made it.

For a command of your own, `recipes.json` is simpler: no manifest, no installation. A plugin is for giving petals to other people.

## Install, switch off, remove

In the panel: **Plugins → Add a .zip…** or **Add a folder…**. A card shows the name, the author as the plugin states it, and every command it runs. Nothing of the plugin runs before you press **I trust it, allow**.

```bash
convertino plugin install word-count.zip     # shows the same card, then asks for "yes"
convertino plugin list
convertino plugin disable word-count
convertino plugin enable word-count
convertino plugin remove word-count
convertino run plugin-word-count-report notes.txt
```

The petals appear on the **Plugins** ring of the files they are for. Type a petal's name while the flower is open to jump to it.

### When its files change

Convertino keeps a SHA-256 hash over all files of the plugin as you allowed them, and checks it before every run. If any file is added, changed or gone, the plugin stays off until you look at the card again (**Look at it** in the panel, or `convertino plugin review <id>`).

The hash covers only the plugin's own folder. A program it takes from `PATH`, such as `python3`, and anything a script downloads or loads from elsewhere, is not covered.

## Make one

[`examples/plugins/word-count`](../examples/plugins/word-count) is a complete plugin for all three systems. Its `plugin.json`:

```json
{
  "id": "word-count",
  "name": "Word count",
  "version": "1.0.0",
  "author": "Convertino",
  "licence": "MIT",
  "description": "Counts lines, words and characters and lists the most used words.",
  "petals": [
    {
      "id": "report",
      "name": "Word count",
      "icon": "hash",
      "for": ["txt", "md", "log", "csv", "srt"],
      "output": "txt",
      "timeout": 60,
      "run": {
        "windows": { "program": "powershell", "args": ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "RemoteSigned", "-File", "{plugin}/count.ps1", "{in}", "{out}"] },
        "any": { "program": "sh", "args": ["{plugin}/count.sh", "{in}", "{out}"] }
      }
    }
  ]
}
```

| Field | What it is |
|---|---|
| `id` | 2 to 40 small letters, digits and dashes. Installing the same `id` again replaces the plugin. |
| `name`, `version`, `author`, `licence` | Required, shown on the card. `license` works too. |
| `description` | Optional, up to 200 characters. |
| `petals` | 1 to 20 of them. |

Each petal:

| Field | What it is |
|---|---|
| `id` | Same rules as above. On the command line the petal is `plugin-<plugin id>-<petal id>`. |
| `name` | On the petal and in the result's file name, up to 30 characters. A petal shows about 12. |
| `for` | Extensions (`"txt"`) or kinds (`"image"`, `"pdf"`, `"video"`, `"audio"`, `"word"`, …). Empty means any file. |
| `icon` | One of Convertino's icon names: `hash`, `text`, `code`, `compress`, `globe`, `terminal`, `qr`, `grid`, `link`, `send`, … Without one it gets the plugin icon. |
| `output` | Extension of the file it makes, such as `"txt"`. Leave it out if the program makes no file. |
| `timeout` | Seconds per file, 300 if not given. |
| `run` | The command for `windows`, `linux` and `mac`, or `any` for those not listed. On a system without a command the petal isn't offered. |

### The command

`program` is either a name on `PATH` (`python3`, `sh`, `ffmpeg`) or a file of the plugin (`{plugin}/bin/tool`). Other paths are refused. On Windows it has to be an `.exe` or `.com`: batch files go through `cmd.exe`, which reads some characters in file names as commands. Start scripts through their interpreter, as the example does.

`args` is a list with one entry per argument. There is no shell, so spaces and quotes in file names are safe and pipes or `*` don't work. These are filled in:

| Placeholder | Becomes |
|---|---|
| `{in}` | Full path of the file |
| `{out}` | Full path of the file to make. Required when there is an `output`, not allowed without one. |
| `{name}`, `{ext}`, `{dir}` | The file's name without extension, its extension, its folder |
| `{plugin}` | The plugin's folder |

The program runs once per file, in the file's folder:

- It reads `{in}` and writes `{out}`, a name that doesn't exist yet: `notes (Word count).txt` beside `notes.txt`. Never change `{in}`.
- Exit code 0 means success. Otherwise the last line it printed is shown as the reason.
- It has no console window and gets no input. When the user cancels or the time is up, it is stopped.
- It must not write into its own folder, because that counts as a change and switches the plugin off. Use the system's temp folder.

### Limits

A plugin has at most 2000 files and 200 MB unpacked. Links, and file names that lead out of the folder or that Windows can't hold, are refused.

A plugin's petals can't be steps of a recipe.

### Try it

```bash
convertino plugin install ./my-plugin --yes    # from the folder, no .zip needed
convertino run plugin-my-plugin-<petal> sample.txt
# the panel's Log button shows the exact command and its arguments
```

After each edit, install it again. To share it, zip the folder; `plugin.json` may be at the top of the `.zip` or one folder down.
