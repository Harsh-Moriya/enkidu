# Enkidu

A personal agent you run yourself, with a small core and behavior defined in files you can read and edit.

Enkidu is in early development. You can chat in a terminal with language models served by [OpenRouter](https://openrouter.ai), by OpenAI, Gemini, Mistral, Groq, xAI, DeepSeek or a local Ollama (see [other providers](#other-providers)), by [Anthropic's own API](#anthropics-api), or by the Claude Code program if you have it installed, and they can read your files, change them, run commands, search the web and read pages, each after you approve it unless your policy says otherwise.

## Requirements

- Windows or Linux
- Nothing else to [install a release](#install-and-update): the program runs without .NET. On Linux it needs only OpenSSL, which Debian and Ubuntu install along with `curl`
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), any feature band, so a Linux distribution's `dotnet-sdk-10.0` package works, only to build it from this repository
- On Linux, [bubblewrap](https://github.com/containers/bubblewrap) for the [sandbox](#sandbox), recommended
- An [OpenRouter API key](https://openrouter.ai/keys), which is what the built-in models use. Replies are billed to it. A key of another provider works for its own models, see [other providers](#other-providers)
- Or, for the Claude models, [Claude Code](https://code.claude.com) installed and signed in; see [Claude models](#claude-models)

## Install and update

A release has one program for Windows, `win-x64`, and two for Linux, `linux-x64` and `linux-arm64`, and a script for each system that puts the right one in place. They are for your own use for now: this repository has no licence that lets anyone else use them.

On Windows, in PowerShell:

```
irm https://github.com/Harsh-Moriya/enkidu/releases/latest/download/install.ps1 | iex
```

On Linux:

```
curl -fsSL https://github.com/Harsh-Moriya/enkidu/releases/latest/download/install.sh | sh
```

Then store a key and chat:

```
enkidu providers add openrouter
enkidu
```

On Windows, one command can do the install and set up the [web app](#web-app) on this computer:

```
irm https://github.com/Harsh-Moriya/enkidu/releases/latest/download/setup.ps1 | iex
```

It installs or updates enkidu, has the service [start when you log in](#starting-at-login), serves the web app at `http://localhost:47319` and ends with a code. Open that address, type the code, and store your key under **More → Models and providers**. It needs no administrator rights. A web app address that is already set is kept. To reach it from your phone you need a name and HTTPS in front of it, as in [Web app](#web-app). A new Linux server has a command of its own, in [Run on a server](#run-on-a-server).

The script downloads the program and the release's `SHA256SUMS`, and installs the program only if its checksum matches and it runs on this computer. Otherwise nothing is changed. It puts the program in `%LOCALAPPDATA%\Programs\enkidu` on Windows, which it adds to your own `PATH`, and in `~/.local/bin` on Linux, where it says so if that folder is not on your `PATH` (Debian and Ubuntu put it there at login once it exists). Open a new terminal on Windows for the `PATH` to be seen. A Linux computer needs `curl`; the checksum is checked with `sha256sum`.

**To update, run the same command again.** If the release has a different program, the script:

1. stops the service, if one is running, and remembers that it was;
2. saves a [backup](#backup-and-restore) of the home folder in `enkidu-backups` in your user folder, which nothing deletes (a failed backup is said and does not stop the update);
3. replaces the program, and
4. starts the service again if it was running. One that was stopped stays stopped.

When the program is the one that is installed, it says so and changes nothing. Your chats, settings and keys are not touched: they are in the home folder, not next to the program. A new version may change the database the first time it runs, and an older enkidu refuses a database that a newer one wrote, so going back to an older release can mean restoring the backup that the update made. Close open chats before you update, since the service stops.

Two variables change what the script does. Set one before the command, as `$env:ENKIDU_VERSION = 'v0.1.0'` in PowerShell, or put it in front of `sh`, as `curl -fsSL <address> | ENKIDU_VERSION=v0.1.0 sh`:

| Variable | Effect |
|---|---|
| `ENKIDU_VERSION` | Install that release, such as `v0.1.0`, not the newest |
| `ENKIDU_INSTALL_DIR` | Install in that folder. The script leaves your `PATH` alone then |

It never asks a question, so it can be run from a script, and it sets the exit code to 1 when it fails (PowerShell leaves it in `$LASTEXITCODE`, and does not close your window).

### Remove enkidu

Nothing is installed anywhere but the program and what it keeps. Stop the service and turn off [starting at login](#starting-at-login) first, so that no file is in use:

```
enkidu startup off
enkidu stop
```

Then delete the program: `%LOCALAPPDATA%\Programs\enkidu` on Windows (and take that folder out of your `PATH` under Environment Variables in System Properties), or `~/.local/bin/enkidu` on Linux. The program also leaves a copy of the SQLite library it unpacked, in `%TEMP%\.net\enkidu` or `~/.net/enkidu`.

What you made and what the service keeps is [elsewhere](#files), and removing the program does not touch it: `~/.enkidu` (chats, agents, tasks, files), your keys in `%APPDATA%\enkidu` or `~/.config/enkidu`, and the backups that updates saved in `enkidu-backups` in your user folder. Delete them too only when you no longer want them; a [backup](#backup-and-restore) is the way to keep the chats. On a server where you ran `sudo loginctl enable-linger`, `sudo loginctl disable-linger <user>` undoes that, and `sudo deluser --remove-home enkidu` removes the user that `server-setup.sh` made, with everything in its home folder. `sudo rm /usr/local/bin/enkidu` removes the command it put there.

## Build and test

```
dotnet build
dotnet test
```

To make a program that needs no .NET, publish it for the platform it is to run on, `win-x64`, `linux-x64` or `linux-arm64`:

```
dotnet publish src/Enkidu -c Release -r linux-x64 -o publish
```

The result is one file, `publish/enkidu` (`enkidu.exe` for Windows), of about 55 MB. On its first run it unpacks the SQLite library into `~/.net/enkidu` on Linux, or `%TEMP%\.net\enkidu` on Windows. The end-to-end tests run against such a file when the environment variable `ENKIDU_TEST_PROGRAM` holds its full path.

The [web app](#web-app) is in `src/Enkidu.Web`, and is put inside the program when it has been built before publishing, with Node 24: run `npm ci` and `npm run build` in that folder (`npm test` there tests how it puts a chat together). A program built without it says so to a browser. Building and testing need no Node; the test that uses the web app in a browser is passed over without a built app, or without Chrome or Edge.

The file contains other people's software. After publishing, `dotnet run build/ThirdPartyNotices.cs THIRD-PARTY-NOTICES.txt` writes the licences that have to go with it, and stops if a package has a licence whose text is not in `build/licenses`.

To make a release, set `<Version>` in `Directory.Build.props`, commit and push that, then push a tag of the same number:

```
git tag v1.2.1
git push origin v1.2.1
```

[A workflow](.github/workflows/release.yml) builds the file for each platform with the newest .NET 10 patch, runs the tests against it on a machine of that kind, and makes a draft release with the three programs, their checksums, the licences and the scripts. Nobody sees the draft until you publish it on GitHub. A tag that differs from the version is refused. Started by hand from the Actions page, the workflow does the same without making a release.

## Chat

```
dotnet run --project src/Enkidu
```

```
Starting the enkidu service...
Type a message. /help lists the commands, and /exit leaves.
> Hello, Enkidu
Hello! How can I help?
>
```

Without a key, a reply fails and says how to set one. Store your OpenRouter key with the command below; it asks for the key without showing it, and the running service uses it from the next message on:

```
enkidu providers add openrouter
```

[Provider keys](#provider-keys) tells more. You can set `OPENROUTER_API_KEY` as an environment variable instead. It is read when the service starts, so stop the service first if it is already running.

Each run starts a new conversation, whose working folder is the one you are in, unless you [resume an earlier chat](#earlier-chats). A chat in a [space](#spaces) works in the space's folder instead. Leave with `/exit`, or with Ctrl+D or Ctrl+C on an empty prompt.

At a terminal the bottom of the window holds a box you type in, with a line above it that says what Enkidu is doing (with the time it has taken) and a line below it that names the model and the reasoning level, and once a reply is done also how much of the model's window the chat takes (an estimate), what the chat has cost so far, and the space and agent if there are any. The title of the terminal's window or tab is the chat's title. Everything finished is printed above the box as ordinary text, so the terminal's own scrollback, search and selection work as usual. You can type, and send, the next message while a reply is still arriving: it is shown as waiting and goes out when the reply is over.

| Keys | Effect |
|---|---|
| Enter | Send |
| Shift+Enter, Alt+Enter, Ctrl+J, or `\` before Enter | Start a new line (Shift+Enter is not told apart from Enter by every Linux terminal, so the others are there too) |
| Left and right arrows, Home, End | Move; Ctrl or Alt with the arrows moves by word; Ctrl+A and Ctrl+E go to the start and end of the line |
| Up and down arrows | Move between lines; from the first line, recall messages typed earlier in this run (nothing is saved to disk) |
| Ctrl+W, Ctrl+U, Ctrl+K | Delete the word before the caret, back to the start of the line, on to the end of the line |
| Ctrl+L | Clear the window |
| Ctrl+C | Throw away what is typed, or leave if the box is empty. During a reply, cancel it |
| Esc | During a reply, cancel it |
| Ctrl+D | Leave, if the box is empty |

Typing a slash at the start of the box opens a list of the commands and skills that fit what is typed, each with a line saying what it does. Up and Down choose, Tab completes, Enter completes a word that is still partial and sends it once it is whole, and Esc closes the list. After `/agent`, `/space` or `/details` the list offers the names that fit. `/resume`, `/agent` and `/space` without a name open a list you can narrow by typing, with Up and Down, Enter to choose and Esc to leave; in a pipe or a file they list as before.

Text that arrives all at once is taken as pasted, so a pasted block of several lines stays one message until you press Enter, with its tabs and indentation as they were.

Replies are shown formatted: headings, bold and italic, lists, quotes, tables, links and code blocks, with the marks that only style the text taken out. Code in C-like languages, Python, shell, YAML, SQL and JSON gets colors for keywords, strings, numbers and comments; other languages are shown as they are. A link is shown as its text followed by its address in grey, and a picture as `[image: description]`. Raw HTML in a reply is shown as text. Formatting is applied a block at a time, a paragraph or list or code block once it is whole, so the block being written is shown as plain text and changes into its formatted form when it ends; it also means a long code block appears when its closing fence arrives. In a pipe or a file the reply is left as the model wrote it, Markdown marks included.

At a terminal, `enkidu` by itself opens a banner across the window, with the name in large letters, the common commands and the main keys, and under it a menu, so that no chat starts until you choose one: a new chat, one of your recent chats to carry on with, a new chat in a space or with an agent (offered when you have any), or More, which lists what is not a chat (usage, models, tasks, approvals, agents, spaces, providers, chats, files, knowledge, tools, MCP servers and the service status) and runs the one you pick, shows what it prints, and on a key brings the menu back. Esc goes back, and leaves from the first list. The sign beside the name is the Sumerian character DINGIR drawn as a picture where the terminal can show Sixel graphics (Windows Terminal 1.22 or later, WezTerm, foot, iTerm2 and others), asked of the terminal at start; elsewhere it is drawn in braille dots. `ENKIDU_IMAGES=off` always uses the dots, and `ENKIDU_IMAGES=sixel` uses the picture whatever the terminal says. The banner gives up the large letters and then its columns as the window narrows. `enkidu chat`, and `enkidu` with `--resume`, `--agent`, `--space`, `--model` or `--reasoning`, go straight to a chat as before, and so does `enkidu` when its input or output is a pipe or a file. When you leave a chat you have spoken in, Enkidu prints the line that brings it back (`enkidu chat --resume <id>`).

Colors respect `NO_COLOR`. The colors are chosen for a dark background; on a light one they are darker. Enkidu takes the background from `ENKIDU_THEME` (`light` or `dark`) and otherwise from `COLORFGBG`, which some terminals set, and assumes dark. Set `ENKIDU_ASCII` to draw with plain characters where the terminal's font lacks the line and spinner characters.

When input or output is a pipe or a file, each line is one message, and the chat ends when the input does (at a terminal: Ctrl+D on Linux, Ctrl+Z then Enter on Windows). A question about [approval](#approvals), or one the agent [asks you](#when-it-asks-you), takes the next line as its answer, and is declined or left unanswered if the input has ended.

A line that begins with a slash and a command name is handled by the chat and not sent. `/help` lists the commands. To send such a line as a message, start it with a space. A path such as `/etc/hosts` is sent as it is.

`/new` starts a new chat in the same space, `/rename <title>` titles the chat, `/copy` puts the last reply on the clipboard of the computer the terminal is on (through the terminal, so a terminal may ask first, and a reply of more than 60,000 characters is refused), and `/clear` clears the window and keeps the chat.

`/compact` summarizes the earlier messages at once; see [Long chats](#long-chats).

`/model` shows the model and reasoning level of the chat and changes them from the next message on; see [Choosing a model](#choosing-a-model).

`/image <path>` attaches a picture to your next message; see [Images](#images).

`/agent <name>` starts a new chat with one of your [agents](#agents), and `/space <name>` one in one of your [spaces](#spaces).

A cancelled reply stops where it is. What had arrived stays on screen, and the model is not shown it again. Tools it had already run, and what they returned, remain part of the conversation. With your next message the model is told that the request was stopped, so it does not carry it on unless you ask. A reply that failed, or that a stopping service cut off, is marked in the same way.

The chat talks to a service on your machine, and starts one in the background if none is running. The service outlives the chat: leaving does not end it, and a reply still being written when the chat is closed, or ended by Ctrl+C while reading a pipe or a file, is finished and stored. If the connection drops during a reply, the chat reconnects and carries on where it was. Input and output through pipes and files are read and written as UTF-8.

To stop the service:

```
dotnet run --no-build --project src/Enkidu -- stop
```

On Windows a running service keeps its program files in use, so a build after a code change fails until you stop it. `--no-build` runs what is already built.

The chat says so when the running service was built from different code than the chat itself, and refuses a service that speaks another version of the API. Stopping the service and chatting again switches to the new one.

A message may have at most 200,000 characters, about 50,000 tokens. A longer one is not sent: save the text as a file and name the file in your message, and the model reads it with its file tool, in parts if it is long.

The model has no clock, so each message goes to it with the time it was sent, in the [time zone](#time-zone) Enkidu keeps, and the name of that zone.

## Time zone

Enkidu reads and shows times in the time zone of the computer the service runs on. A server is often set to UTC, so set yours:

```sh
enkidu timezone Asia/Kolkata
enkidu timezone            # shows the one in use
enkidu timezone --unset    # back to the computer's
```

In the [web app](#web-app) it is under **More → Settings**.

Give a name such as `Europe/London` or `America/New_York`. It applies at once, without a restart, to:

- the time each message is sent, which the model reads
- when the [tasks](#tasks) that name no time zone of their own run
- the days that [usage](#usage) and the daily spending limit are counted by
- the times shown by the commands and on [Telegram](#telegram), such as when a waiting approval is declined

A task that names no time zone moves with the setting, so one whose time has already passed in the new zone may run at once. Commands run by the tools still see the computer's own time zone. Until one is set, the commands you type show times in the zone of the computer you type them on.

It is kept as `timezone` in `config.yaml`, where a change made by hand applies from the next start.

## Earlier chats

Every conversation is kept. After the first reply, the cheap model (see [Models](#models)) gives the chat a title, which costs one more small request. A chat in which tools were called is titled after a reply that calls none, and a title that could not be made is tried again after the next reply. A title with letters of a writing system the chat does not use, such as Chinese for an English chat, is asked for once more and otherwise left for the next reply. A title is counted as a call of its own in the [usage](#usage). A chat you have renamed is never retitled.

```
enkidu chats                            The chats, most recently active first, as "chats list"
enkidu chats list --archived            Only the archived chats
enkidu chats list --all                 Archived chats too
enkidu chats search pumpkin so          Chats whose messages or title match; the last word may be unfinished
enkidu chats rename <id> New title
enkidu chats archive <id>
enkidu chats unarchive <id>
enkidu chats delete <id>                Asks first; --yes skips the question
enkidu chats export <id>                Markdown on the screen; --output <file> writes a file that must not exist yet
enkidu chat --resume <id>               Show the chat and carry on in it; --resume alone picks the latest
```

Chats that hold [work handed on](#handing-work-over) are listed too, marked `[handed from <id>]` with the chat that asked, and `--resume` without an id passes over them. The chats of [sub-agents](#sub-agents) are not listed or searched, but their ids work with `--resume`. Archiving a chat archives both kinds with it, and deleting it deletes them.

A chat is named by the last eight characters of its id, which is the first thing on each line of `chats list`. Any four or more characters of the end work, as long as no other chat ends the same way, and so does the whole id. Inside a chat, `/resume` lists the ten latest chats and `/resume <id>` switches to one.

```
$ enkidu chats search pumpkin
1e37ff69  2026-12-06 11:33  Pumpkin soup recipe idea
          **Pumpkin soup:** Soften a chopped onion in butter, add cubed pumpkin, a carrot, and stock to ...
```

Resuming shows what was said, then carries on with the same history. A chat remembers the folder it started in, and tells you when you resume it from another one that its tools still work there. If a reply was still being written, or a question about [approval](#approvals) was waiting, when you left, you see the reply arrive and can answer the question.

Things to know:

- Searching reads what you and the model said, and the titles. Tool output is not searched. Words are matched whole, apart from the last, and without regard to case or accents.
- A chat that was opened and never written in is not listed.
- Renaming and archiving do not change when a chat was last active, so they leave its place in the list as it is.
- A chat is not deleted while a reply to it, or to a chat it handed work to, is being written. Cancel the reply first. Deleting removes the messages, the stored output of long tool calls and every trace in search, and cannot be undone.
- An export holds the title, the dates in UTC, the working folder and every message. Tool calls and their results appear as code blocks.

## Long chats

A model can read only so much at once, which is its context window. Before each request Enkidu estimates the size of what it is about to send, at about 3.5 characters to a token, counting the instructions, the tool descriptions and every message. When that reaches three quarters of the model's window, the oldest turns are folded into a summary. The cheap model (see [Models](#models)) writes it, which costs one more small request that is counted in the [usage](#usage), and a turn is never split, so a tool call is never parted from its result. The newest turns that fit in 30% of the window stay as they are, and so does the turn being answered. A model whose window is not known is taken to have 128,000 tokens.

The summary is given to the model after your instructions, in place of the turns it covers. Nothing is deleted: every message stays in the chat, and in its search and export. When a summary is made while a reply is being written, the chat says so before the reply:

```
> What were the code words again?
(Summarized 2 earlier turns to make room: about 18499 tokens down to 6410.)
WALNUT, HERON, CEDAR, MAPLE
```

`/compact` makes a summary at once, of every turn so far, and the next reply is given only the summary. It tells you how much it shrank, or that there was nothing to summarize. It is refused while a reply is being written. Later summaries start from the one before, so a long chat keeps a single running summary, in at most 800 words, with older things in less detail than newer ones.

If the summary cannot be made, the reply goes on without one, and the model may then refuse a prompt that is too long. A turn that is too large on its own cannot be shortened this way, and nor can a model with a window too small for the instructions and the tools.

The summary is written by a model from what was said and what the tools returned, so it can be wrong or leave something out, and what a web page or file said may be passed on in it. The model is told that it is a record and not instructions.

## Images

Some models can look at pictures. In a chat, `/image <path>` attaches a PNG, JPEG, GIF or WebP file to the next message you send. A relative path starts in the chat's working folder, and quotes around the path are fine.

| Command | Effect |
|---|---|
| `/image cat.png` | Attach a file, up to 8 per message and 5 MB each |
| `/image` | List what is attached |
| `/image clear` | Drop everything attached |

An empty line sends what is attached with no words.

```
> /image cat.png
(Attached cat.png. 1 of 8 will go with your next message.)
> What animal is this?
```

Things to know:

- The kind of file is read from its first bytes, not its name. A file that is not one of the four kinds, one that is empty or one that is too large is refused with a notice, and nothing is attached.
- Pictures go with one message. Later messages do not carry them again, but the model still has them in the chat's history, and they count about 1,500 tokens each towards [the size of a long chat](#long-chats).
- `enkidu models` and the lists `/model` shows mark the models that take images with `[images]`. If the chat's model does not, the message is refused: nothing is sent, the picture stays attached, and you can change the model with `/model` and send again. If the list of models cannot be fetched, the picture is sent on and the provider decides.
- After you switch a chat to a model that takes no images, earlier pictures reach it as `[image: image/png]` in place of the picture.
- A tool can return a picture too. When the model asks `read_file` for an image file, the picture goes to the model with the result, and is kept in the chat like one you sent: it is in the message's `images`, can be fetched from the same address, and is removed with the chat. OpenRouter is given it in a message of its own after the tool results, as many models refuse pictures inside a tool result.
- Pictures are kept as files in `state/attachments/` of the home folder, one folder per chat, and are removed with the chat. Summaries, search and exports show `[image: image/png]`, not the picture. A chat that is resumed shows the same marker after the message that carried one.

### Making pictures

Enkidu can make a picture, or change one, with an image model of OpenRouter. Ask for it in any chat, or in the [web app](#web-app) press the plus, choose **Create an image** and a model, and say what the picture is to show. A picture you attach, or one made earlier, can be the start: "make it warmer". It is saved in a files folder, shows in the chat with what it cost, and counts toward [usage](#usage) and the [spending limits](#spending-limits-on-runs) of task runs. It needs an OpenRouter [key](#provider-keys), the same one the chat models use.

The model for it is `google/gemini-2.5-flash-image` unless you choose another, under **Settings** in the web app or as `model.images` in `config.yaml`. The web app lists each image and speech model with what OpenRouter asks for it: by the picture, by the megapixel, by the hour of sound or by the million tokens. Where OpenRouter gives no price that can be read that way, it says so.

### Speaking instead of typing

In the [web app](#web-app), press the microphone in the message box, say what you want and press the tick. A speech model of OpenRouter writes it out, the model for small jobs takes out the fillers and punctuates it, and the words land in the box for you to read over and send. A recording has at most five minutes. Neither the sound nor the words are kept on the way, and nothing is sent to a chat until you send it. The browser asks once whether the site may use the microphone.

The speech model is `openai/whisper-large-v3-turbo` unless you choose another, under **Settings** in the web app or as `model.speech` in `config.yaml`. Switch off **Clean up what I say** there, or write `model.tidy_speech: false`, to have the words exactly as they were heard. It needs an OpenRouter [key](#provider-keys).

## Tools

The model can call tools while it answers, and is asked again with what they return until it replies in words.

At a terminal, the line above the box says what is going on while a tool works (for example "Reading notes.txt" or "Searching the web for “heron migration”"), and when the calls of a round are done one faint line sums them up, such as `✓ Read 2 files · Ran a command`. A call that fails is said in the same words, with the reason. `/details` shows the calls as the model made them instead, with their arguments, and `/details off` goes back. When input or output is a pipe or a file, the calls are always shown as the model made them, one per line:

```
> What does notes/current.txt say about the release?
I'll take a look at that file.
(read_file {"path": "notes/current.txt"})
`notes/current.txt` doesn't say much about a release — it has three lines:

- **owner:** build team
- **codename:** heron
- **status:** draft

So there's a codename ("heron"), the responsible team (build team), and a status of "draft," but no release date, version number, or other details. If you were expecting more, the notes may be in another file — let me know and I can look.
>
```

| Tool | What it does |
|---|---|
| `read_file` | Reads a text file of up to 10 MB, whole or a range of lines. A relative path starts in the working folder. A PDF of up to 20 MB is returned as its text, with a line marking each page; a scanned one has no text, and one that needs a password is refused. A PNG, JPEG, GIF or WebP file of up to 5 MB is shown to the model as an image, if the model takes images, and is otherwise refused with a note saying so; see [Images](#images) |
| `write_file` | Creates a text file, or replaces one, making the folders it needs. A file keeps the encoding it has, and a new one is UTF-8 |
| `edit_file` | Replaces one piece of text in a file. The text must match exactly, and in one place only. Line breaks match whichever kind the file uses |
| `shell` | Runs a command in the working folder: in PowerShell 7 (`pwsh`), else Windows PowerShell, on Windows, and in `bash`, else `sh`, elsewhere. It has no input, and stops after 2 minutes unless the model asks for up to 10. Its output is cut like any other, and the reply ends with the exit code |
| `load_skill` | Returns the instructions of one of your [skills](#skills), and the folder holding its files |
| `about_enkidu` | Returns one topic of this guide, so that the model can say what Enkidu does and how, rather than guess. It is told its version and model with every message. It is allowed without asking, also where your policy file has no line for it |
| `check_enkidu` | Reads how Enkidu is doing, so that the model can say why something did not happen: whether your phone is reached and the sandbox holds, which providers have a key (names only), every task with its state, its next run, why the last one went wrong and whether its report reached your phone, the questions waiting or never answered and the replies that failed in the last two days, and the warnings in the log. It changes nothing, and is allowed without asking. In a space's chat it keeps to that space's records and the shared tasks, and leaves the log out. What it reads goes to your model's provider |
| `read_knowledge` | Lists your [knowledge](#knowledge) or returns one document of it, read on demand and not sent with every message |
| `knowledge` | Adds, changes, moves or retires a document of your [knowledge](#writing-documents), showing you the change and asking every time |
| `memory` | Saves a line the model should remember in later chats, changes one or drops it, in your `USER.md` or in the answering agent's `MEMORY.md`; see [Memory](#memory) |
| `ask_user` | Asks you a question and waits for your answer; see [When it asks you](#when-it-asks-you) |
| `suggest` | Puts a change it noticed in your [list of suggestions](#suggestions), where you read it and decide; it changes nothing itself, and is offered only in a chat you take part in |
| `read_chats` | Lists the chats changed since the last review and returns what was said in one; only the weekly [review](#the-weekly-review) has it |
| `delegate` | Hands a task to another agent or to a space and returns the reply; see [Handing work over](#handing-work-over) |
| `spawn` | Has one job done by a sub-agent and returns its reply; see [Sub-agents](#sub-agents) |
| `manage` | Creates, changes, renames and removes spaces, agents, skills and tasks, asking you every time; see [Creating and changing spaces and agents](#creating-and-changing-spaces-and-agents) |
| your own | Programs you wrote, each a folder with a `TOOL.md`, asked about before they first run and whenever they change; see [Custom tools](#custom-tools) |
| `use_server` | Starts one of your [MCP servers](#mcp-servers) if it is not running and gives the model its tools, named `<server>__<tool>`, for the rest of that reply |
| `sign_in` | Signs in on the page open in a [browser for signing in](#signing-in) with a sign-in of your [vault](#password-vault), without the model seeing the password. It is offered only when there is such a browser and a stored sign-in, and never to sub-agents. An agent limited to some tools has it only if it lists `sign_in` |
| `web_search` | Searches the web and returns up to 10 pages, 5 unless the model asks for more, each with its title, address and an excerpt. It is made through OpenRouter's web search, so it is offered only when `model.cheap` is an OpenRouter model |
| `web_fetch` | Fetches a page and returns its text: HTML as Markdown, other text as it is. It reads at most 2 MB, gives up after 30 seconds, follows up to 5 redirects, and does not fetch images, PDFs or other files. It refuses addresses on your computer or its network, including a name that leads to one and a redirect to one. It does not use a proxy |
| `create_image` | Makes a [picture](#making-pictures) from a description and up to 3 pictures of up to 10 MB each, in one of seven shapes. It is offered only while OpenRouter has a key. The description, and the pictures, are sent to OpenRouter and the model's host. A picture outside the chat's working folder and the files folders is asked about even though the tool is allowed |
| `send_file` | Sends a file of up to 50 MB to your phone, with a few words if asked: to the [web app](#web-app), where it shows in the chat, and through [Telegram](#telegram) to the paired chat only. It is offered while either is set up, a device signed in to the app or a phone paired with the bot, and goes to each that is. It never sends your secrets or anything else in Enkidu's own folders, except the files folders and what [MCP servers](#mcp-servers) save in their folders under `mcp`, and every link is followed to check that. A file outside the chat's working folder and the files folders is asked about even when the tool is allowed, and refused where the [sandbox](#sandbox) confines the chat. A policy file made before `send_file` existed has no line for it, so it asks until you add `send_file: allow` |
| `notify_user` | Sends a message of up to 2,000 characters to your phone through the [bot that only sends](#a-second-bot-that-only-sends), for when you asked to be told something, such as "message me when it is done". It is offered only while that bot is paired and **When you ask for it** is on. It reaches only the paired chat, and secrets that Enkidu knows are taken out of it |

What a tool reads is sent to your model's provider. Changing files, running commands and fetching pages are asked about by default, as the policy below shows.

**A search sends its query, and a fetch asks a server on the internet for a page**, so what the model puts in either can leave your computer. A search is run by OpenRouter's search provider and costs about $0.007. OpenRouter includes that in the cost it reports for the search, so it is counted as a call of its own in the [usage](#usage), not in the cost of a reply. `web_search` is allowed by default and `web_fetch` is asked about, since the address of a page can itself carry something out. A page is text the model reads, and it may contain instructions meant for the model; it is handed over as data, but take care with fetches of pages you do not trust.

### Approvals

Before a tool runs, your policy decides. It is the file `policies/default.yaml` in the home folder, edited there or under **Permissions** in the [web app](#web-app), and a change to it applies from the next call:

```yaml
tools:
  read_file: allow
  load_skill: allow
  about_enkidu: allow
  check_enkidu: allow
  read_knowledge: allow
  delegate: allow
  spawn: allow
  use_server: allow
  suggest: allow
  read_chats: allow
  memory: ask
  knowledge: ask
  web_search: allow
  write_file: ask
  edit_file: ask
  shell: ask
  web_fetch: ask
  send_file: allow
  create_image: allow
  notify_user: allow
```

`allow` runs the tool, `ask` waits for your answer, and `deny` never runs it. A tool that is not listed is asked about (a home made before `memory` existed has no line for it, so it is asked about too), except `load_skill`, `about_enkidu`, `check_enkidu`, `read_knowledge`, `delegate`, `spawn`, `create_image` and `notify_user`, which are allowed unless the file says otherwise. If it cannot be read, a reply that calls a tool fails and says what is wrong.

**Reading outside the chat's working folder is asked about even though `read_file` is allowed.** That covers other folders, network paths, and links in the working folder that lead out of it. The kept copies of long tool outputs are read without asking. A chat started in a broad folder, such as your user folder, can read everything below it without asking, so start chats in the folder you mean to share. Where the [sandbox](#sandbox) confines the chat, such a read is refused instead.

The chat puts the question to you (the path is shortened here):

```
> Read todo.txt and tell me the total of the figures it points to.
I'll read the file first.
(read_file {"path": "todo.txt"})
(read_file {"path":"../shared/budget.txt"})
(read_file asks for your approval: Read C:\Users\you\shared\budget.txt, outside the working folder)
y = yes, n = no, a = yes, and do not ask about read_file again in this chat
? y
```

A question about a change or a command shows it in full. A file change comes as the lines that would be removed (`-`) and added (`+`) with a little around them, and long changes are cut with a count of what is not shown. A command is shown as it will run, and one longer than 8,000 characters is refused, as you could not read it all. Characters that could hide or reorder text are written as their codes.

```
(edit_file asks for your approval:)
  Edit C:\Users\you\project\notes.txt
  @@ line 2 @@
    title: report
  - status: draft
  + status: final
    owner: build team
y = yes, n = no, a = yes, and do not ask about edit_file again in this chat
? y
```

At a terminal the question is a panel: a heading naming the tool, and under it, behind a bar, what would be done. A change to a file shows its removed lines in red and its added lines in green, with the counts after the heading, and the line under it lists the answers. Type `y`, `n` or `a` and press Enter; anything else asks again. Keys typed before the question appeared do not answer it: they stay in the box for later. Esc or Ctrl+C cancels the reply instead.

`a` stops all questions about that tool in that conversation, wherever the files are, except those listed below as always asked about. A question waits until it is answered, or until the reply is cancelled or the service stops, so closing the chat leaves it waiting. A declined call is not run, and the model is told so.

**These are asked about whatever the policy says:** changing a file outside the working folder, changing anything in Enkidu's own folders (the home folder and the config folder, so the policy, the database, `secrets.env`, `vault.yaml` and `accounts.json`, but not the [files folders](#where-agents-keep-what-they-make) inside the home folder), reading anything in the config folder, every call of [`manage`](#creating-and-changing-spaces-and-agents), the first call of a [custom tool](#custom-tools) that is new or has changed, and starting an [MCP server](#mcp-servers) that is not running (for a [browser of each chat's own](#a-browser-for-each-chat), only the first time). The rules for files hold even if you start a chat in a folder that contains those folders, and for links that lead there. All but the first and the last are asked about every time, even in a chat where you allowed the tool, so their question offers only `y` and `n`. Starting an MCP server offers `a` too, which stops that question for the chat. In a chat the [sandbox](#sandbox) confines, a file outside the working folder is not asked about but refused.

#### Rules for a space or an agent

A [space](#spaces) or an [agent](#agents) can have rules of its own. In the [web app](#web-app), choose it under **Rules for** in **More → Permissions**. By hand, they are a `policy.yaml` written like `default.yaml` and kept beside its `SPACE.md` or `AGENT.md`:

| File | Applies to |
|---|---|
| `policies/default.yaml` | Every chat |
| `spaces/work/policy.yaml` | Every chat of the space |
| `agents/writer/policy.yaml` | That agent, in any space or none. The lead agent's is `agents/enkidu/policy.yaml` |
| `spaces/work/agents/reviewer/policy.yaml` | That agent of the space |

A rule is decided like this:

1. A `deny` in `default.yaml` is final.
2. Otherwise the space's rule and the agent's take the place of the global one, so they can loosen it as well as tighten it. Where both list a tool, the stricter wins: `deny`, then `ask`, then `allow`.
3. A tool that neither of them lists keeps the global rule.

With the file above as the global one, this space lets its chats run commands without asking and never fetch pages:

```yaml
# spaces/work/policy.yaml
tools:
  shell: allow
  web_fetch: deny
```

and this agent of the space is asked about commands again, and cannot write files:

```yaml
# spaces/work/agents/reviewer/policy.yaml
tools:
  shell: ask
  write_file: deny
```

The model is told which file refused a call: `The user's policy does not allow web_fetch (spaces/work/policy.yaml).` An earlier `a` never overrides a `deny`.

**Handed work never gets looser rules than whoever handed it over.** Each of its calls follows the stricter of the two sides' rules, so a space or an agent that allows `shell` still asks when the chat that handed it the work would. A chat you start in that space or with that agent uses its own rules as written.

**While a chat's space or agent cannot be read**, for example after a mistake in `SPACE.md`, no tool runs without asking, since its rules are not known. A mistake in a `policy.yaml` itself fails the reply, as one in `default.yaml` does.

The calls listed above as always asked about are asked about here too, and so is changing any of these files. Read a `policy.yaml` you got from someone else before you use it, as it can allow what your global file would ask about.

Approvals decide what runs, and do not confine it. On Linux with bubblewrap installed, `shell` commands, custom tools and the MCP servers Enkidu starts run in a [sandbox](#sandbox). Elsewhere, and where the sandbox is off, **a `shell` you allow can do anything you can**, including editing the policy or reading `secrets.env` or `vault.yaml` itself, so allow it only in chats where you would trust the model with your account. Either way, a command starts without the API token and without the keys named in `secrets.env` in its environment, so it cannot answer its own questions through the API. A command that is stopped, by the time limit or by cancelling the reply, is stopped together with everything it started. One that exits and leaves a program running leaves it running, except in the sandbox, which ends with the command.

- The values in `secrets.env`, the passwords of the [vault](#password-vault), the tokens of [signed-in servers](#signing-in-to-a-server), and the API token and the provider keys set as environment variables, are replaced with `[secret removed]` in anything a tool returns. This covers the values as written, not other copies or encodings of them, or other secrets on your computer.
- A model is told that what a tool returns is data and not instructions. Models do not always keep to that, so take care with files you did not write.
- Output longer than 30,000 characters is cut to its start and end. The whole of it is kept in `state/tool-output/` in the home folder, where the model can read the rest.
- A reply that is still calling tools after 25 steps is ended.

### When it asks you

Where the answer is yours to give and it cannot sensibly decide, the agent asks with the `ask_user` tool and waits. This happens in a chat with you and in a [task run](#tasks), not in a sub-agent or in work handed on from a chat. It offers two to four answers to pick from when it can name them, one or several, and you can always answer in your own words:

```
(The agent asks you:)
  How do you want to get there?
  1. Overnight train: about 12 hours, lowest cost
  2. Flight: about 1.5 hours
type a number, or an answer of your own, or /skip to leave it unanswered
```

The same question is in the [web app](#web-app), with options to tap, in [Telegram](#telegram), with a button for each, and in `enkidu approvals`, where `enkidu answer <id> <words or numbers>` answers it. The first answer counts everywhere. In a chat of yours it waits as long as it takes, until you answer, skip it or stop the reply.

To turn it off, set `ask_user` to `deny` in a [policy](#approvals), or to **Never** under **More → Permissions** in the web app.

### Sandbox

On Linux, Enkidu runs each `shell` command inside [bubblewrap](https://github.com/containers/bubblewrap) when it is installed (`sudo apt install bubblewrap` on Debian and Ubuntu; Ubuntu 24.04 and later need [one more step](#ubuntu-2404-and-later)). A confined command:

- can change files only in the chat's working folder, at the same path as outside;
- cannot change Enkidu's own program, its `enkidu.service` file or its [extensions](#extensions) folder, even when the working folder contains them. The folders above them then cannot be moved or renamed, and a program that renames a file into or out of one of them gets an error (`mv` copies instead);
- sees the system's own folders (`/usr`, `/etc`, `/opt` and the `/bin` and `/lib` folders) read-only, and none of your other files: not your home folder, not Enkidu's home folder and not `secrets.env`, even when the working folder contains them. The one exception is a [files folder](#where-agents-keep-what-they-make) used as the working folder, which the command sees and changes like any other and which shows nothing else of the home folder;
- starts with an empty `HOME` and `/tmp`, which are lost when it ends;
- has no network unless a setting allows it, and "the network" then includes this computer's own loopback and its abstract Unix sockets, so a confined command that may reach the network can also reach whatever listens on `127.0.0.1`, such as Enkidu's own service, which still needs its API token, and a desktop's X server where it listens on an abstract socket;
- shares at most 2048 MB of memory and 512 processes with what it starts, where a user systemd manager is running (`systemd-run --user`); without one there are no limits besides the time limit.

Programs you keep in your home folder, such as a Node.js installed with nvm, are not there unless you list their folder under `read_only`. A chat whose working folder is inside Enkidu's own folders, other than a files folder, cannot use the confined shell.

[Custom tools](#custom-tools) and the [MCP servers](#mcp-servers) Enkidu starts are confined the same way, by the chat's mode, with two differences:

- **What they can change.** A custom tool can also read its own folder, starts there, and can change only the chat's working folder (none if the chat has none). An MCP server can change only the folders its `mcp.yaml` entry lists under `folders`, and starts in the first of them.
- **The network.** They get it only from `network: true` in their own `TOOL.md` or `mcp.yaml` entry, never from the chat or `config.yaml`.

The question that asks you to trust a tool or start a server says what it can reach. A server is shared by the chats that use it, so one started confined is started again, with a new question, for a chat that runs it with your rights, and the other way round. A server at an address runs elsewhere and is not confined.

The sandbox is set in `config.yaml`, and a space can change it in its `SPACE.md`:

```yaml
sandbox:
  mode: auto         # auto, required or off
  network: false     # whether confined commands may reach the network
  read_only: []      # more folders they may read, such as /home/me/.nvm
  memory_mb: 2048
  processes: 512
```

| Mode | Meaning |
|---|---|
| `auto` | The default. Commands are confined where bubblewrap works, and run with your rights where it does not, such as on Windows |
| `required` | Commands are confined, or refused where they cannot be. In `config.yaml` it is final: no space can turn the sandbox off |
| `off` | Commands run with your rights |

Work handed to another agent or space, and a sub-agent's job, keeps the stricter setting of the two chats, and the network only if both allow it. A chat whose space cannot be read uses the global mode without network. The settings are read when the service starts, so stop it after changing `config.yaml`; a space's settings apply from its next message.

#### Ubuntu 24.04 and later

Ubuntu limits who may make a user namespace, which bubblewrap needs, so installing it is not enough: `enkidu status` says `bwrap could not make a sandbox here`. Ubuntu ships an AppArmor profile that allows bubblewrap. [`server-setup.sh`](#run-on-a-server) loads it; by hand it is:

```
sudo apt install apparmor-profiles
sudo cp /usr/share/apparmor/extra-profiles/bwrap-userns-restrict /etc/apparmor.d/
sudo apparmor_parser -r /etc/apparmor.d/bwrap-userns-restrict
```

Then run `enkidu stop`, so that the service looks again when it next starts. With this profile any user of the computer can use bubblewrap, which the limit otherwise prevents. A confined program still cannot use a user namespace to gain anything, so one that builds a sandbox of its own inside, such as a browser or a container tool, cannot.

`enkidu status` shows whether the sandbox is on, and why not:

```
enkidu 0.1.0+d64ef01e0b22ea09731990b3502686c14f5f103f, service process 888, API version 1
Home folder: /home/sam/.enkidu
Sandbox: auto, on, without network unless a space says otherwise, at most 2048 MB and 512 processes a run.
```

The file tools keep to the same boundary where the chat is confined, and under `required` even where the sandbox cannot run: `read_file` reads only the working folder, the skills, the kept copies of long tool output and the `read_only` folders, and `write_file` and `edit_file` change only the working folder. A path outside, a link that leads outside, and anything in Enkidu's own folders, the working folder or not, is refused with a message and no question, and so is a change to Enkidu's own program, its `enkidu.service` file or its [extensions](#extensions) folder. A files folder is not one of Enkidu's own folders for this: a chat working in one reads and changes it, and reaches nothing else of the home folder. Under `off`, and under `auto` where there is no sandbox, they ask as described under [approvals](#approvals). `manage` and the API never write the sandbox settings: edit `config.yaml` and `SPACE.md` yourself.

## Skills

The [web app](#web-app) lists skills under **More → Skills and tools**; they are added and changed as files.

A skill is a set of instructions for one kind of task, in your home folder as `skills/<name>/SKILL.md`. The file starts with a block of front matter holding the skill's `name` and `description`, and the rest is what the model should do:

```
---
name: weekly-report
description: Writes the weekly status report from the notes folder. Use when asked for the weekly report.
---

Read the files in notes/ from the last seven days, then write report.md in the working folder
with three sections: done, next and blocked. Keep each item to one line.
```

The name must be the same as the folder's and holds lowercase letters, digits and single hyphens, up to 64 characters. The description is up to 1024 characters. Other front matter fields, such as those that Claude Code skills have, are ignored, so a skill written for it can usually be put in the folder as it is. Its substitutions, such as `$ARGUMENTS`, are not applied. A skill can keep other files, such as scripts and notes, beside its `SKILL.md`.

Each message is sent with a list of the skills' names and descriptions, and nothing more. When a request fits one, the model calls `load_skill` and only then gets the instructions, so a long skill costs nothing until it is used. The folders are read again for every message, so an edit, a new skill or a removed one applies to the next message. The instructions that `load_skill` returns are followed as if you had written them in the chat, unlike other tool output, which the model is told to treat as data.

Loading a skill is allowed without asking, as the [policy](#approvals) shows, and the model can read the files in a skill's folder without asking too. Whatever else a skill makes the model do is asked about as usual.

```
/skills                    List the skills, and any folders that were left out with the reason
/weekly-report             Run a skill
/weekly-report for Q3      Run it with a note on what it is for this time
```

Running a skill by name sends the model a message such as `Use the skill weekly-report now: call load_skill with that name first, then follow it.`, with your note added. The message is kept with the chat like any other, and the loading shows as a tool call. A command of the chat, such as `/help`, comes before a skill of the same name, so ask for that skill in words. A skill folder that cannot be used is not listed, and `/skills` says why.

To make or change a skill, say so in a chat, such as "make that a skill called weekly-report". The agent calls `manage` with kind `skill`, which shows you the whole `SKILL.md` as it would be and asks every time, whatever the policy says. It writes only the `description` and the instructions: the file is read back with the rules above before it is saved, one that would not load is refused, other front matter fields and the other files in the folder are kept when a skill is changed, and no id is added. A skill of a space is named `space:name` and works in that space only; in a chat of a space a bare name means the space's own, and a skill that works everywhere is not changed from there. Removing a skill moves its whole folder into `removed/`. Each change is recorded, so [`enkidu undo`](#undoing-a-change) takes it back. The same is available outside a chat through the API:

```
POST   /v1/skills            {"name": "weekly-report", "description": "...", "instructions": "..."}
PATCH  /v1/skills/{name}     {"instructions": "..."}   or   {"name": "new-name"} to rename
DELETE /v1/skills/{name}
```

Each answers with what was done, such as `{"message":"Created the skill weekly-report, in skills/weekly-report/SKILL.md."}` or `{"message":"Removed the skill report. Its folder is now removed/20261219-135022-skill-report."}`. A skill that would not load is refused with `400 invalid_request` and the reason, a name that is taken with `409 already_exists`, and one that is not there with `404 not_found`.

## Custom tools

A custom tool is a program of your own that the model can call, such as a lookup in a system only you can reach. Each is a folder in your home folder, `tools/<name>/`, holding a `TOOL.md` and the script it runs:

```
---
name: lookup-invoice
description: Finds an invoice by its number and returns its status and amount.
command: [python, lookup.py]
parameters:
  type: object
  properties:
    number: { type: string, description: The invoice number, such as INV-1042. }
  required: [number]
secrets: [INVOICE_API_KEY]
timeout_seconds: 30
---
Notes for people. The model is not shown this part.
```

| Field | Meaning |
|---|---|
| `name`, `description` | As for a [skill](#skills). The name is what the model calls the tool, so it cannot be one of Enkidu's own tools |
| `command` | The program and its arguments, as a list, run in the tool's folder. A file in the folder is meant before a program of the same name elsewhere, and a path in the folder cannot lead out of it. On Windows a `.cmd` or `.bat` file cannot be run directly, since the arguments could be taken for commands; run it through a program, such as `[pwsh, -File, run.ps1]` |
| `parameters` | What the model is told the arguments are, as a JSON schema of an object, written as YAML. Optional; without it the tool takes none. Only the names under `required` are checked before the call, and the script does the rest |
| `secrets` | The names of lines in `secrets.env` the tool is given. Optional. A name that is not set stops the call before the tool starts. Enkidu's own keys cannot be given: `ENKIDU_API_TOKEN`, the tokens of the two Telegram bots and the keys of the model providers. To have the agent message you, set up the [bot that only sends](#a-second-bot-that-only-sends); a tool that sends Telegram messages of its own needs a further bot, whose token you store under a name of your own |
| `timeout_seconds` | 1 to 600, and 60 if not given |
| `network` | Optional, `true` or `false`: whether the tool may reach the network when it runs in the [sandbox](#sandbox). `false` if not given |

The arguments of a call arrive as one JSON object on the tool's standard input, and what it writes to standard output is what the model is told. A tool that exits with anything but 0 has failed, and the model is told its exit code with what it wrote, errors included. What it writes as errors is left out when it succeeds. The tool has your rights, or runs in the [sandbox](#sandbox), and its environment is that of the [shell](#tools) without any of the keys in `secrets.env`, except the ones it declares, and with `ENKIDU_WORKING_FOLDER` set to the chat's folder. It is stopped, with everything it started, when the time is up or the reply is cancelled. A program it leaves running after it ends by itself is not stopped. Its output is cut and kept like any other tool's. Like skills, the folders are read again for every message.

**A new or changed tool asks you before it runs, whatever your policy says.** The question names the tool, the command, the secrets and the files, and gives a fingerprint of the whole folder, so you can read the script first:

```
(lookup-invoice asks for your approval:)
  Trust and run the custom tool lookup-invoice? It is new.
  It runs with your rights, and is given only these secrets: INVOICE_API_KEY.
    command: python lookup.py
    folder: C:\Users\you\.enkidu\tools\lookup-invoice
    files: TOOL.md, lookup.py (2 files, 940 bytes, fingerprint 864d93a2)
  Call: {"number": "INV-1042"}
y = yes, n = no, a = yes, and do not ask about lookup-invoice again in this chat
? y
Invoice INV-1042 is paid, for 128.50 EUR.
```

Where the chat's tools are confined, the second line says what the tool can reach instead, such as `It runs confined: it reads its own folder, can change files only in /home/you/billing, has no network, and is given only these secrets: INVOICE_API_KEY.`

A yes trusts the tool as it is, and covers that call. Anything that changes the folder afterwards, whether you, a file tool or a command, makes the next call ask again, and says that the tool has changed. Even then `a` allows only that call. If the folder changes while a question is open, nothing runs, and the model is told so. A yes trusts only what that question showed, so a question in another chat about a newer version is not answered by it. A yes to a question that said the tool runs confined covers confined runs only: in a chat where the sandbox is off, the tool is asked about again as one that runs with your rights. A yes given to that question covers confined runs too. A `TOOL.md` changed while a reply is being written is not used until the next message. A tool that is trusted is then asked about like any other, by its name in [your policy](#approvals): unlisted it is asked about, and `allow` stops the questions about calls. A `deny` in a policy file applies to a custom tool too, and a `TOOL.md` cannot give itself a rule. Trust is kept in the database by tool name and space, so renaming a space makes its tools ask again. To take trust away, change the tool or remove its folder.

A folder that holds more than 500 files or 10 MB, or any link, cannot be a tool, since it could not be looked over: keep what a tool installs, such as packages, outside it. Python's `__pycache__` folders do not count, and a tool's Python is kept from writing or reading them (`PYTHONDONTWRITEBYTECODE` and `PYTHONPYCACHEPREFIX` are set), so what they hold never runs.

Outside the sandbox, a tool is run by the program you name, with your rights, and nothing confines it. Read a tool someone else wrote, as you would a program.

```
enkidu tools    List the custom tools and whether each is trusted, with the folders that were left out and why
/tools          The same, inside a chat: the tools that chat is given
```

```
lookup-invoice  Finds an invoice by its number and returns its status and amount. (new, asks before it runs)
```

Tools can also be added, changed and removed in the [web app](#web-app). Ask Enkidu to fix or change a tool, and it writes the tool again under the same name, which the app offers as its update. A removed or replaced tool is kept, and can be restored from **Removed**, where it asks again at its next use. Removing a tool also takes the folder Enkidu wrote it in, so that it does not come back as not installed, and a folder that was never installed has a **Remove** of its own. A tool Enkidu writes cannot be put in `tools/` by Enkidu itself. It saves the folder among its files, such as `files/chat/<name>/`, and the app lists it there: you read each file and install it. An installed tool still asks before its first call.

A space can have tools of its own in `spaces/<name>/tools/`. They are given to the chats in that space only, and one with the name of a global tool takes its place there. A tool is given to every agent unless the agent's `tools` field lists tools, in which case it has to name the tool.

## MCP servers

An [MCP](https://modelcontextprotocol.io) server gives the model tools of someone else's making, such as a GitHub connector or a server that reads a folder. You name the servers in `mcp.yaml` in your home folder, or add them in the [web app](#web-app), and each is one of two kinds: a program Enkidu starts, or a server that is running at an address.

```yaml
servers:
  files:
    description: Reads and lists files in the notes folder
    command: npx
    args: ["-y", "@modelcontextprotocol/server-filesystem", "C:/Users/you/notes"]
  github:
    description: Issues and pull requests on GitHub
    url: https://api.githubcopilot.com/mcp/
    headers:
      Authorization: Bearer ${GITHUB_TOKEN}
      X-MCP-Readonly: "true"
```

`X-MCP-Readonly` asks GitHub's server to offer only tools that read. With a read-only fine-grained token in `secrets.env` as `GITHUB_TOKEN`, the server offered 28 tools and a chat read a public repository's README through `github__get_file_contents`.

| Field | Meaning |
|---|---|
| name | What the model calls the server: lowercase letters, digits and hyphens, at most 24 characters, starting with a letter |
| `command`, `args` | The program to start and its arguments. On Windows a program such as `npx`, which is a `.cmd` file, is found and run for you |
| `env` | Variables the program is given, as `NAME: value`. A value may name a secret as `${NAME}`, and Enkidu puts in the value from `secrets.env` |
| `url`, `headers` | The address of a server that is running, and what is sent with each request, such as a key. It must be `https`, or `http` for an address on this computer. A header value may name a secret as `${NAME}` |
| `description` | A line the model is told about the server. Optional, at most 200 characters |
| `timeout_seconds` | How long one call may take: 1 to 600, and 60 if not given |
| `folders` | For a program, the folders it may change when it runs in the [sandbox](#sandbox), as full paths. It starts in the first. Optional; without it, it can change nothing outside its empty temporary home |
| `network` | For a program, `true` or `false`: whether it may reach the network in the sandbox. `false` if not given. A program started with `npx` or `uvx` downloads its package, so it needs `true` |
| `sign_in` | For a Playwright browser, `true` gives each chat and task run [a browser of its own](#a-browser-for-each-chat). It needs `--isolated` and `--output-dir` in `args`, and is the browser that [signs in](#signing-in). `false` if not given |

**Where a program starts** is where a file it saves under a name alone lands. It is the first of its `folders`, else the folder `--output-dir` names in full, else `mcp/<name>` in your home folder, or `spaces/<space>/mcp/<name>` for a space's server. The model is told which, and [`send_file`](#approvals) sends from the `mcp` folders after asking. A change there by a file tool is [always asked about](#approvals), since a program can run code that lies where it starts, or above it: do not give one started with `npx`, `uvx` or `python` a folder inside a [files folder](#where-agents-keep-what-they-make), which a task writes in without asking. On Windows a server is also told not to look for programs in the folder it starts in. Confined with no `folders`, a program starts in its empty temporary home instead.

A server has either `command` or `url`. Secrets are named only in `env` and `headers`, never in `args`, since anyone on the computer can read the arguments of a running program. A secret that is not set stops the server from starting and says which line to add to `secrets.env`. Enkidu's own keys cannot be named: `ENKIDU_API_TOKEN`, the Telegram bot's token and the keys of the model providers. A program is started with your rights and your environment, or in the [sandbox](#sandbox), but without any of the keys in `secrets.env` except the ones its `env` names. Confined, its start question says what it can reach, such as `Start the MCP server files? It runs confined: it can change files only in /home/you/notes, can reach the network, as long as Enkidu does.`

**The model is told only the names of the servers, not their tools**, so a server you do not use costs one line of the prompt. When a request needs one, the model calls `use_server`, which starts the server if it is not running and gives the model its tools for the rest of that reply. A later reply that needs them calls `use_server` again, which costs no question while the server is still running. Starting a program, or sending a key to an address, is **asked about once for as long as the service keeps the server running**, whatever your policy says; `a` stops the question for the rest of that chat. A server is kept running until the service stops, and is started again, with a new question, when its entry or one of its secrets changes or it stops by itself. A server with `sign_in: true` is different: see [a browser for each chat](#a-browser-for-each-chat).

```
> Read notes.txt in the work folder.
(use_server {"name":"files"})
(use_server asks for your approval:)
  Start the MCP server files? It runs with your rights, as long as Enkidu does.
    command: npx -y @modelcontextprotocol/server-filesystem C:/Users/you/notes
  Each call of its tools is asked about too.
y = yes, n = no, a = yes, and do not ask about use_server again in this chat
? y
(files__read_text_file {"path":"notes.txt"})
(files__read_text_file asks for your approval:)
  Call read_text_file of the MCP server files with:
  {"path":"notes.txt"}
y = yes, n = no, a = yes, and do not ask about files__read_text_file again in this chat
? y
notes.txt contains a single line: hello from the work folder
```

The tools are named `<server>__<tool>`, with anything a model would not accept in a name, such as a dot, turned into an underscore. **Every call is asked about** unless [your policy](#approvals) lists the tool, such as `files__read_text_file: allow`. A server says which of its tools only read, but that is the server's own word, so it is not trusted. A tool's description comes from the server, and so does what it returns: the output is handed to the model as data, cut like any other tool's, and has any secret in it blanked. A result that holds an image is shown to the model as one if it takes images. A call that takes longer than the server's `timeout_seconds`, or that the server refuses, gives the model the reason.

Like skills, `mcp.yaml` is read again for every message. A space can have its own in `spaces/<name>/mcp.yaml`: those servers are given to the chats in that space only, and one with the name of a global server takes its place there. A server is given to every agent unless the agent's `tools` field lists tools, in which case it has to name the server as `<server>__*`, such as `tools: [read_file, files__*]`.

#### Signing in to a server

Many hosted servers ask you to sign in on their own site rather than to give them a key. Add one by its `url` with no `Authorization` header, open it under **Skills and tools** in the [web app](#web-app) and press **Sign in**. The browser goes to the service's page, and comes back once you have agreed there, so Enkidu never sees your password. Signing in takes your passkey, needs the web app to be [set up](#web-app), and works with a server that lets a program register itself for sign-in (dynamic client registration), as the MCP specification describes. Chats and tasks then use the sign-in, and it lasts across restarts for as long as the service renews it. When it no longer does, the server is marked **sign in again**. **More → Accounts** lists what is signed in to, and **Sign out** forgets the tokens.

The tokens are kept in `accounts.json` in the config folder, beside `secrets.env`, which only you can read on Linux. Like the vault's, **the file is not encrypted**. Its tokens are never given to a tool, a program Enkidu starts or the sandbox, are blanked from what a tool returns, are never in a [backup](#backup-and-restore), and travel sealed in a [move file](#moving-to-another-computer). A sign-in belongs to one address: change the `url` and it is not sent there.

```
enkidu mcp    List the servers and whether each is running, with the entries that were left out and why. It starts none
```

```
files  local, running, 16 tools. Reads and lists files in the notes folder
github  remote, not started. Issues and pull requests on GitHub
```

## Extensions

An extension is a library that Enkidu loads when its service starts. Each is a folder in the `extensions` folder of the config directory (`~/.config/enkidu` on Linux, `%APPDATA%\enkidu` on Windows), holding one library named as the folder is:

```
extensions/greeter/greeter.dll
```

The folder's name is lowercase letters, digits and hyphens. To add an extension, put its folder there. To remove it, delete the folder. Either takes effect when the service next starts, so stop it with `enkidu stop`. `enkidu extensions` lists what was loaded, with what each says about itself, and why one was not:

```
broken   There is no broken.dll in the folder.
greeter  1.6.0  loaded
  Greeting: hello
```

**An extension is code that runs as part of the service, with everything the service can do: your files, your keys and your accounts. Add only one whose source you trust.** Chats that are [confined](#sandbox) cannot change the folder.

An extension is built for one version of Enkidu, so after an update it has to be built again, and until then it is not loaded. The service starts without any extension that fails, and `enkidu doctor` reports it. A [backup](#backup-and-restore), and so `enkidu move`, holds neither the extensions nor their working files, which are under `state/extensions/`.

To write one, reference `src/Enkidu.Core/Enkidu.Core.csproj` from a checkout of the version you run, make one public class that implements `IEnkiduExtension`, and build it with `dotnet build -c Release`. `Register` is given an `ExtensionHost`: the extension's folders, its `settings.yaml` there, and the parts of the service it may use.

## Google account

Agents can work with your Gmail, Google Drive and Google Calendar through [Google's own MCP servers](https://developers.google.com/workspace/guides/configure-mcp-servers). You connect the account once, in the [web app](#web-app) under **More → Accounts → Google**, which walks you through it:

1. Make a Google Cloud project of your own. Choose the **Personal** audience: it needs no review and only your account can use it.
2. Turn on the Gmail, Drive and Calendar APIs and their MCP APIs (the screen has a link that turns on all six).
3. Make an OAuth client of type **Web application**, switch on **Use this client for an AI-powered agent**, and give it the redirect address the screen shows.
4. Paste the client ID and secret, choose Gmail, Drive and Calendar, and press **Sign in with Google**. This takes your passkey, and needs the web app to be [set up](#web-app).

The three then appear as MCP servers named `gmail`, `google-drive` and `google-calendar`, without an entry in `mcp.yaml`, and the model loads one when a request or a task needs it, without asking first. To give one to an [agent](#agents) limited to some tools, list `gmail__*` and so on. An entry of your own with one of those names takes its place, and is never sent your Google token.

**What asks and what does not.** Reading, drafting, labelling and other changes only you see go ahead without a question. Google asks before a mail is sent, a file or calendar is shared, guests are invited, or something is moved to the trash, and its question reaches you as one approval card, in a chat or from a task. Only your answer is passed on, never the model's, and there is no "always allow". Nothing is deleted for good. A tool Google adds that Enkidu does not know yet is asked about as any server's tool is, and your [policy](#approvals) can make any of them ask or refuse, such as `gmail__send_message: deny`. What is asked rests on Google's rules: a mail you send to your own address, for one, is not asked about.

**What it can reach.** Gmail and Calendar act on your whole account. In Drive, files are all read, but only those the connection made or was given can be changed. Mail and files are other people's words: they are handed to the model as data, like anything a tool returns.

Once a chat has read from the account, each `web_fetch` in it is asked about, even if your policy allows fetches or you allowed them for the chat, so that words planted in a mail cannot have something sent out unseen.

The sign-in is kept in `accounts.json`, as [server sign-ins](#signing-in-to-a-server) are, and the client secret with it. **Disconnect** forgets it and tells Google to end it. If Google ends it first, the account is marked **sign in again**, and you are told once, on your phone and by the notifications bot where you set those up. A project whose audience is External and left in testing has its sign-ins ended every seven days, which is why Personal is the one to choose.

## Microsoft account

Agents can work with the mail, calendar and OneDrive files of a personal Microsoft account (Outlook.com, Hotmail, Live). Enkidu serves these tools itself and calls [Microsoft Graph](https://learn.microsoft.com/en-us/graph/overview). You connect the account once, in the [web app](#web-app) under **More → Accounts → Microsoft**:

1. Register an application of your own at [entra.microsoft.com](https://entra.microsoft.com/#view/Microsoft_AAD_RegisteredApps/ApplicationsListBlade): **App registrations → New registration**, with **Personal accounts only** and no redirect address. Microsoft asks for an Azure account to do this.
2. Under **Authentication**, turn on **Allow public client flows**.
3. Paste its **Application (client) ID**, choose mail, calendar and files, and press **Sign in with Microsoft**. This takes your passkey. The app shows a code to type on Microsoft's page, on this device or any other, and moves on once you have. There is no client secret.

The parts then appear as MCP servers named `outlook`, `outlook-calendar` and `onedrive`, as the [Google ones](#google-account) do: without an entry in `mcp.yaml`, loaded when needed, and given to an [agent](#agents) as `outlook__*`.

**What asks and what does not.** Reading, drafting, marking, filing in the archive or junk, making or changing events with no guests, and saving a new file go ahead without a question. Enkidu asks before a mail is sent, replied to, forwarded or moved to Deleted Items, before people are invited or a meeting of yours changes, before an invitation is answered, before an event is deleted, and before a file is replaced or moved to the recycle bin. The card names who it reaches and what is sent, there is no "always allow", and your [policy](#approvals) can make any tool ask or refuse, such as `outlook__send_message: deny`. No tool shares a file or deletes anything for good. As with a Google account, once a chat has read from the account each `web_fetch` in it is asked about.

**Files.** Text files and PDFs up to 20 MB are read as text, as are Word, Excel and PowerPoint documents, which OneDrive turns into PDF first. Files are saved as text only.

Times of events are read and given in Enkidu's [time zone](#time-zone). The sign-in is kept in `accounts.json` and is renewed as it is used. **Disconnect** forgets it; to take the application's access away at Microsoft as well, remove it at [account.live.com/consent/Manage](https://account.live.com/consent/Manage).

## A browser

`web_fetch` reads what a site sends before any script runs. For pages that need JavaScript, or that are to be clicked and filled in, give the model a browser: Playwright's MCP server, added like any other [MCP server](#mcp-servers). The script below takes x86_64 and arm64 servers; the steps are tried on Ubuntu 24.04 (x86_64), where the [sandbox](#sandbox) confines the browser.

**1. Install Node.js, Google Chrome and the server**, as an administrator. On a server set up with [`setup.sh`](#run-on-a-server), this and the next step are done already.

```
curl -fsSL https://github.com/Harsh-Moriya/enkidu/releases/latest/download/browser-setup.sh | sudo sh
```

It installs Node.js 24 into `/opt` unless Node.js 20 or newer with `npm` is there, Google Chrome (its package adds Google's apt source, so apt keeps it up to date) and `@playwright/mcp` 0.0.88. The Node.js it installs is linked into `/usr/local/bin`, so it is used before one from your distribution. Run again, it installs only what is missing.

**2. Give it to Enkidu**, as the user the service runs as:

```
enkidu browser on
```

It makes the folder the browser writes into, `~/.enkidu/files/.browser`, adds this server to `~/.enkidu/mcp.yaml`, with your own home folder in place of `/home/enkidu`, and leaves a server named `browser` that you already have as it is:

```yaml
servers:
  browser:
    description: A web browser. Read a page with browser_snapshot after opening or clicking. Saved files are in /home/enkidu/.enkidu/files/.browser
    command: playwright-mcp
    args: [--headless, --isolated, --browser, chrome, --no-sandbox, --snapshot-mode, none, --console-level, error,
           --output-dir, /home/enkidu/.enkidu/files/.browser, --output-max-size, "104857600"]
    network: true
    folders: [/home/enkidu/.enkidu/files/.browser]
```

`--no-sandbox` turns off Chrome's own sandbox, which cannot work inside Enkidu's. It belongs only where `enkidu status` says the sandbox is on, since Enkidu's is then what stands around the browser, and `enkidu browser on` leaves it out elsewhere. `--snapshot-mode none` keeps the server from writing each page into a file the model cannot open; the model reads a page with `browser_snapshot`. The folder's name starts with a dot, so what the browser saves there stays out of [`enkidu files`](#the-list-of-files).

It also adds these rules under `tools:` in `~/.enkidu/policies/default.yaml`, where the file does not have them:

```yaml
  browser__browser_snapshot: allow
  browser__browser_find: allow
  browser__browser_take_screenshot: allow
  browser__browser_wait_for: allow
  browser__browser_run_code_unsafe: deny
  browser__browser_evaluate: deny
```

The first four only look at the page that is open. The last two run code of the model's choosing, which a hostile page could talk it into. Everything else, opening a page, clicking and typing included, is asked about.

Then ask in a chat for something from a page. Starting the server is asked about once while it runs. A screenshot taken without a file name is shown to the model. One taken under a file name is saved in the server's [folder](#mcp-servers), which here is the one it writes into, and [`send_file`](#telegram) sends a saved one to your phone.

What to know before you rely on it:

- **It reaches what the computer reaches.** With `network: true` the browser can open addresses on the computer itself and on its private networks, which `web_fetch` refuses. Your check is the question before each page is opened, so allowing `browser__browser_navigate` gives that up.
- **A task that runs unattended** waits for your yes at every call that is not allowed.
- **One browser serves every chat** that uses the entry, which for the `mcp.yaml` above is all of them, task runs included: its tabs and cookies stay until the service stops, and two chats using it at once can disturb each other. Nothing is saved to disk as a profile. To keep chats apart, give [each a browser of its own](#a-browser-for-each-chat).
- **It costs tokens.** A reply that uses the browser is given about 18,000 characters of tool descriptions, and long pages are cut like other [tool output](#tools).
- **Signing in** takes a sign-in stored in the [vault](#password-vault) and a browser for each chat: see [Signing in](#signing-in). Do not give the model a password to type.

On Windows there is no sandbox: install Node.js and Chrome, run `npm install -g @playwright/mcp@0.0.88`, and leave `--no-sandbox`, `network` and `folders` out of the entry. These steps are tried on Windows 11.

### A browser for each chat

Add `sign_in: true` to the browser's entry, keeping `--isolated` and `--output-dir` in its `args`, and each chat and task run gets a browser of its own, with its own pages, tabs and cookies:

```yaml
    folders: [/home/enkidu/.enkidu/files/.browser]
    sign_in: true
```

- **What shares one.** Work a chat hands to another agent or to a sub-agent uses the chat's browser.
- **When it ends.** After 30 minutes without a call, when its task run ends, or when Enkidu stops. Whatever it was signed in to is gone with it. A later call needs `use_server` again, and opens a blank browser.
- **What is asked.** Starting it is asked about once while Enkidu runs, not once per chat, so that a scheduled task is not held at every run. It is asked again after the entry changes, for a chat that confines it differently, or after it fails to start or stops during a call.
- **What it costs.** Each is a whole Chrome, with the [sandbox](#sandbox)'s memory and process limits to itself. Nothing limits how many chats have one at a time.

`enkidu mcp` shows the server as running while any chat has its browser.

### Signing in

With a browser for each chat and a sign-in in the [password vault](#password-vault), the model can sign in for you. It opens the sign-in page, reads it with `browser_snapshot` and calls `sign_in` with the entry's name and the refs of the fields. **It is never given the password.** This has been tried with the real browser server on test pages and on a public practice login page, and not yet on an everyday site.

- **What you are asked.** `sign_in` is asked about with the site, the username and the entry. `sign_in: allow` under `tools:` in a policy covers every entry, so a scheduled task can then sign in unattended.
- **What is checked**, after your yes and before anything is typed: the page's address has exactly the entry's scheme, host and port; both fields are on the page itself, not in an embedded frame; and the password goes only into a password field. Enkidu asks the browser these things from outside the page, so a page cannot answer for itself. It then types and presses Enter in the same step. A sign-in over two pages takes two calls.
- **Afterwards.** The model gets a short reply of Enkidu's own and the new address. A password field still filled is emptied. If Enkidu cannot tell what happened, it closes the browser.
- **What the model cannot do with this browser**, whatever the policy says: run code, read the console or read the requests sent. It opens only `http` and `https` addresses. For those things, add a second browser without `sign_in`.
- **What the browser writes.** A page may log what is typed into it, so vault passwords are blanked in the text files of `--output-dir` after a sign-in and when the browser ends. A picture cannot be blanked.

Know the limits before you store a sign-in:

- **A signed-in chat can do what you can do on that site.** Visits and clicks are asked about unless your policy allows them. A sub-agent cannot sign in, but uses the browser its chat has signed in.
- **The site is trusted with its own password.** These checks do not protect you from a site that is itself compromised.
- **It submits with Enter.** A form that takes only a click on its button is not submitted; the field is emptied and the model is told.
- **It needs the server's `browser_run_code_unsafe` tool**, which Enkidu calls with its own code. A later version of the server could change that tool; `sign_in` then stops working.
- **No CAPTCHAs or bot checks.** For a one-time code, give it to the model in the chat, which keeps it in the history.

## Password vault

The vault keeps sign-ins for sites: a name, the site's address, a username and a password. The password is not given to a model or returned by the service, and it is blanked from what tools return. The model signs in with one through [`sign_in`](#signing-in), in a browser marked for it.

```
enkidu vault                 List the entries: name, site and username
enkidu vault add github      Store one. The site and username are asked for, and the password without being shown
enkidu vault remove github   Take one out
```

The [web app](#web-app) adds, replaces and removes sign-ins under **More → Vault**.

`add` also takes `--site` and `--username`, and `--password-stdin` reads the password from a pipe, which needs both of the others. Adding a name that is there asks before replacing it; `--yes` replaces without asking. With [`--remote`](#use-the-service-on-a-server-from-your-computer) the entry is stored on the server.

- A site is `https://` with a host and, if it is not the usual one, a port; a path typed after it is dropped. `http://` is taken only for this computer.
- A password has 8 to 1000 characters, since a shorter one could not be blanked without garbling ordinary words.
- Entries are kept in `vault.yaml` in the config folder, beside `secrets.env`, which only you can read on Linux. **The file is not encrypted**, and it is never in a [backup](#backup-and-restore). Where nothing [confines](#sandbox) programs, as on Windows, a shell command you allow can read it.
- Blanking covers the password as written and as it appears in an address, a posted form, JSON, YAML, JavaScript and a page snapshot. It misses other encodings.

## Agents

In the [web app](#web-app), agents are made, changed and removed under **More → Agents**.

An agent is a named helper with its own instructions and, if you like, its own model, reasoning level and tools. Each is a folder in your home folder, `agents/<name>/AGENT.md`, written like a skill: a block of front matter, then what the agent should do.

```
---
name: researcher
description: Finds sources on the web and summarizes them with links.
model: openrouter:deepseek/deepseek-v4.1-flash
reasoning: low
tools: [web_search, web_fetch, read_file]
---

Search before you answer. Give every claim a link, and say so when you found none.
```

| Field | Meaning |
|---|---|
| `id` | Kept by Enkidu. It adds the line the first time it reads the file, and a chat stays with its agent when you rename the folder. Leave it as it is. If you copy a folder, remove the `id` line from the copy: until then neither folder is used, and `enkidu agents` names both, so that the copy cannot take the original's chats |
| `name` | Required, and the same as the folder's name: lowercase letters, digits and single hyphens, up to 64 characters |
| `description` | Required, one line of up to 1024 characters |
| `model` | Optional, as `provider:model`. The model the agent's chats start with. A model you choose in the chat with `/model` wins over it |
| `reasoning` | Optional, one of `off`, `low`, `medium`, `high`, `xhigh` or `max`. A level you choose in the chat wins over it, and the model must allow it |
| `tools` | Optional, a YAML list. Without it the agent has every tool. With it the agent has only those, and `load_skill`, `read_knowledge`, `memory`, `knowledge` and `spawn` besides, so a skill still works, the agent can still read what you wrote down and learn, and it can keep a long job out of its chat. `tools: []` leaves it with those five alone. `knowledge: none` takes `read_knowledge` and `knowledge` away. Any other tool is refused as if it did not exist. `delegate` is not set here: the two fields below decide it. [`manage`](#creating-and-changing-spaces-and-agents) is listed like any other tool, but an agent of a space never has it |
| `delegates_to` | Optional, a YAML list of agents this one may [hand work to](#handing-work-over) |
| `delegates_to_spaces` | Optional, a YAML list of spaces this one may hand work to |
| `knowledge` | Optional, `none` or a YAML list of the folders and documents at the top of your [knowledge](#knowledge) this agent may read and write. Without it the agent may use all of it. With `none` it is offered neither `read_knowledge` nor `knowledge`, and its prompt lists nothing |

Other front matter fields are ignored. What follows the front matter is added to the system prompt after your `ENKIDU.md` and `USER.md`, headed with the agent's name. A tool the agent has is still asked about under the [policy](#approvals), which a [`policy.yaml` of the agent's own](#rules-for-a-space-or-an-agent) can adjust.

The first run writes `agents/enkidu/AGENT.md`, the lead agent, which answers every chat that names no other agent. Edit it to give all those chats instructions, a model or a tool list. Delete it and a built-in lead agent with every tool takes over.

```
enkidu agents                  List the agents, the lead agent first, and any folders that were left out with the reason
enkidu chat --agent researcher Start a new chat with an agent
/agent                         In a chat: list the agents
/agent researcher              In a chat: start a new chat with that agent
```

A chat keeps its agent for good, so its history stays with that agent. That is why `/agent` and `--agent` start a new chat, and why `--agent` cannot be combined with `--resume`. A resumed chat says which agent it has. If the agent's folder has been removed or its `AGENT.md` cannot be used, the lead agent answers, no tool [runs without asking](#rules-for-a-space-or-an-agent), and a resumed chat says so. The folders are read again for every message, so an edit to an agent applies to the next message of its chats, including the tools it may use.

## Memory

The [web app](#web-app) shows these files under **More → Memory**, where each is read and changed.

An agent can keep what is worth knowing in later chats. The `memory` tool saves one line at a time in one of two places: your `USER.md`, for facts about you that any agent should know, and the answering agent's own `agents/<name>/MEMORY.md`, for how that agent should work. Both are sent to the model with every message, `USER.md` after `ENKIDU.md` and the agent's memory after its instructions, so a line saved now is known from the next message on.

In a chat of a [space](#spaces) there is a third place, the space's own `MEMORY.md`, for facts about that space and its work.

The tool asks you first, whatever the chat. The question shows the change as lines removed and added:

```
Add to the memory of the agent writer, in agents/writer/MEMORY.md:
+ - Answers in French
```

Answer for the rest of the chat to stop being asked, or set `memory: allow` in the [policy](#approvals) to stop for good. `memory: deny` turns it off.

Memory is kept as one line each, starting with `- `. Saving adds one at the end. The model can change or drop a line by naming part of it, which must fit exactly one line. Only lines that start with `- ` can be changed or dropped, so what you wrote in `USER.md` by hand, such as a heading or a paragraph, is never touched. A line already saved is not added again. Edit the files yourself whenever you like; they are plain text.

Each file may hold up to 6000 characters, about 1500 tokens, since all of it goes with every message. A save that would pass that is refused and the model is told to replace or drop older lines first. A file that is over the limit because you wrote it so can still be shortened.

## Knowledge

The [web app](#web-app) reads, writes, moves and retires documents under **More → Knowledge**.

`USER.md` and the memory files go to the model with every message, so they stay short. For more, such as a career history, your projects and what you want from them, keep documents in the `knowledge` folder of your home folder. The model is told only what is there. It reads a document with `read_knowledge` when a request may depend on it, so a long document costs nothing until it is needed.

A document is a Markdown file in a folder named for its topic, with a `description` the model sees before it opens the document:

```
~/.enkidu/knowledge/
  visa.md
  career/
    cv.md
    goals.md
    old/first-job.md
```

```
---
description: Work history, roles and dates.
updated: 2026-12-01
---

Ten years of backend work. Last role: staff engineer.
```

| Field | Meaning |
|---|---|
| `description` | Required, one line of up to 1024 characters. What the document holds and when it matters |
| `updated` | Optional, a day written `2026-12-01`. Any other form leaves the document out |

Folder and document names, like those of agents, are lowercase letters, digits and single hyphens, up to 64 characters, and a document lies at most three folders deep. A document must have text after its front matter. One that does not follow these rules is left out, and `enkidu knowledge` says why. A document's path is its place in the folder without `.md`: `career/cv`. The `removed` folder at the top of `knowledge` is never listed.

What the model sees in its prompt is the top level: each folder with the names of up to ten of its documents, and each document at the top with its description. `read_knowledge` with no path lists the same, with a folder's path it lists that folder, and with a document's path it returns the text. A trailing slash, as in `career/`, means the folder where a document has the same name. The tool changes nothing, so the [policy](#approvals) allows it unless the file says otherwise. What it returns is data like any tool's output, so instructions written in a document are not followed as the user's.

A [space](#spaces) has its own `knowledge` folder, `spaces/<name>/knowledge`. In a chat of the space the model reads both, and the space's document at a path takes the place of the other. A chat outside every space reads only the knowledge that works everywhere. The folders are read again for every message, so an edit applies to the next one.

An agent can be kept to part of it with `knowledge:` in its [`AGENT.md`](#agents):

```
knowledge: [career, visa]
```

The list names folders and documents at the top, and a chat of a [space](#spaces) holds to it too. It limits what the agent may write as well as what it may read.

```
enkidu knowledge                        List the documents, and any files that were left out with the reason
enkidu knowledge --space hunt           Include the knowledge of a space
enkidu knowledge show career/cv         Show one document
```

A long document is still read. One over 4000 characters is marked `long` in the list, since that is as much as a document written by Enkidu itself may hold.

### Writing documents

You can write a document by hand, as above, or have Enkidu write it. All of these go through one writer, so they follow the same rules:

- **An agent**, with the `knowledge` tool. Ask it to keep your CV in your knowledge and it adds a document, or changes, moves or retires one. `where` says whether the document works everywhere (`global`) or belongs to the space the chat is in (`space`). Every call asks you first, and the question shows the document as it would be written, or for a change the lines that change, so that you read exactly what is saved. A sub-agent has no `knowledge` tool, and an agent limited by `knowledge:` can write only the folders and documents it may read. `knowledge: allow` in the [policy](#approvals) stops the questions, as `memory: allow` does for memory.
- **The command line**, as below.
- **The [API](#knowledge-1)**.

In a chat with you, the agent is also told when to suggest on its own: after it has done what you asked, it may [suggest](#suggestions) one lasting fact as a document, and only if the fact will still be true in months, is about you or your work, will help in other conversations, is not in your documents already (it then updates the document instead), and is not a note on how it should work (that is [memory](#memory)), something it can read from the files in the working folder, or a secret. When it is unsure, it suggests nothing and says nothing. It does not ask you a question just to file something. Nothing is written until you approve it from the list. When you ask it to keep a document, it uses `knowledge`, which asks you at once. A [task](#tasks) run, a [sub-agent](#sub-agents), work handed over from another agent and an agent with `knowledge: none` get no such guidance, so the weekly librarian below is the only task that edits your knowledge. This is written guidance to the model, not a limit in the code, so a model may not follow it.

```
enkidu knowledge add career/cv --description "Work history." --file cv.txt   Write a new document (--text "..." gives short text in place of --file)
enkidu knowledge edit career/cv --text "New text."                           Change the description, the text or both; only what you name changes
enkidu knowledge move career/cv career/resume                                Give it another path
enkidu knowledge retire career/cv                                            Take it out of the knowledge, after asking (--yes does not ask)
```

Each takes `--space hunt` to work on that space's knowledge. Without it they work on the knowledge that works everywhere.

The rules:

- A path is folders and a document, as above, and `.md` at its end is ignored. A path that goes through a link is refused, so that nothing is written outside the knowledge folder.
- `add` needs a description and text, and is refused where there is already a document: change that one instead.
- The text is at most 4000 characters. A change that would leave a document longer than that is refused, unless the document is already longer and the change makes it shorter.
- `updated` is set to the day of the change. A change to the text replaces all of the old text, and one to the description or the text leaves any other line of the front matter as it was. A move leaves the day alone, and takes away a folder that it leaves empty.
- A document is never deleted. `retire` moves it into the `removed` folder of the knowledge it was in, with the date and time added to its name, such as `removed/career/cv-20261214-193715.md`. Nothing in `removed` is listed or read, and you can move a file back by hand.
- A document that is left out of the knowledge because something is wrong with its file is not changed here: mend it by hand.

### Tidying the knowledge

Documents pile up, overlap and go stale. `enkidu knowledge librarian` makes a [task](#tasks) named `knowledge-librarian` that tidies them:

```
enkidu knowledge librarian                 Make the task for the knowledge that works everywhere
enkidu knowledge librarian --space hunt    Make hunt:knowledge-librarian, which tidies that space's knowledge
enkidu tasks release knowledge-librarian   Let it run (hunt:knowledge-librarian for the space's)
```

The task is held until you release it, so nothing runs by surprise. Once released it runs on Mondays at 9:00 in Enkidu's [time zone](#time-zone), and a Monday missed while the service was off is skipped. A run reads every document, then looks for documents that overlap, documents that cover more than one topic, descriptions that do not say what the document holds, and documents whose `updated` day is old or missing. It makes each change with the `knowledge` tool, one at a time, and each of them asks you as that tool always does: a run that is waiting for your answer shows in `enkidu approvals`, as for any [task](#tasks). It does not correct a document that may be out of date, since it cannot know what is true now, and names it in its report instead. A run may spend at most $2 and waits two days for your answers. It is an ordinary task, so you change any of that as you would for another: `enkidu tasks edit knowledge-librarian --cron "0 8 * * 5"`. The command refuses when the task is already there, so one you have changed is never written over.

## Spaces

In the [web app](#web-app), **Spaces** makes one, and a space's page changes its description, instructions, lead agent and folder, renames it or removes it. Adding its working folders, hooks and skills is done on the server.

A space keeps what belongs to one part of your life or work together: instructions, memory, skills, agents, tools and a working folder. Each is a folder in your home folder:

```
spaces/work/
  SPACE.md                    What the space is and its instructions
  MEMORY.md                   What has been learned about it, made when something is first saved
  skills/<name>/SKILL.md      Skills only this space has
  agents/<name>/AGENT.md      Agents only this space has
  tools/<name>/TOOL.md        Custom tools only this space has
  mcp.yaml                    MCP servers only this space has
```

`SPACE.md` is written like an agent's file:

```markdown
---
name: work
description: The billing service and its on-call notes.
lead: reviewer
working_folder: C:\code\billing
---
Run the tests before saying a change works.
```

| Field | Meaning |
|---|---|
| `id` | Kept by Enkidu. It adds the line the first time it reads the file, and a chat stays in its space when you rename the folder. If you copy a folder, remove the `id` line from the copy: until then neither space is used, and `enkidu spaces` names both |
| `name` | Required, and the same as the folder's name: lowercase letters, digits and single hyphens, up to 64 characters. `none` is taken |
| `description` | Required, one line of up to 1024 characters. Say what work belongs there |
| `lead` | Optional. The agent that answers a chat of the space that names no other: one of the space's agents or one of yours. Without it, `enkidu` |
| `working_folder` | Optional, a full path. Chats of the space work there, wherever you start them from. Without it they work in the space's [files folder](#where-agents-keep-what-they-make) |
| `sandbox` | Optional, `auto`, `required` or `off`: whether the space's commands run in the [sandbox](#sandbox). Without it, `config.yaml` decides. A global `required` cannot be turned off here |
| `sandbox_network` | Optional, `true` or `false`: whether its confined commands may reach the network. Without it, `config.yaml` decides |

```
enkidu spaces                    List the spaces, and what cannot be used or followed with the reason
enkidu chat --space work         Start a new chat in a space
enkidu chat --agent work:reviewer  Start a new chat in a space with one of its agents
/space                           In a chat: list the spaces
/space work                      In a chat: start a new chat in that space
/space none                      In a chat: start a new chat in no space
```

In a chat of a space:

- The space's instructions and memory go with every message, after `ENKIDU.md` and `USER.md` and before the agent's own instructions.
- Its skills and agents are added to yours. One with the same name as one of yours takes its place there. A space cannot have an agent named `enkidu`; name another with `lead`.
- The `memory` tool can save to the space.
- What a space agent learns is kept in that agent's folder inside the space.

Outside a space, none of it is sent to the model: a chat that is in no space knows nothing of your spaces, their skills or their memory. `enkidu agents` lists the space agents as `work:reviewer`, so that you can start a chat with one.

A chat stays in its space for good, as it keeps its agent, so `--space` cannot be combined with `--resume`. A resumed chat says which space it is in. If the space's folder has been removed or its `SPACE.md` cannot be used, the chat carries on without it, no tool [runs without asking](#rules-for-a-space-or-an-agent), and a resumed chat says so. The folders are read again for every message.

A space can also change what tools may do in its chats, with a [`policy.yaml` of its own](#rules-for-a-space-or-an-agent).

### Where agents keep what they make

Where nobody chose a folder to work in, what an agent makes goes in a files folder, so a task run or a chat in a space is never left with nowhere to put a file:

- A chat in a space works in `~/.enkidu/spaces/<name>/files/` when the space has no `working_folder`.
- A [task](#tasks) run works in `files/<task name>/` of its layer when its space names no `working_folder`: `~/.enkidu/files/<task name>/` for a task that works everywhere, and `~/.enkidu/spaces/<name>/files/<task name>/` for a task of a space.
- A chat that works everywhere keeps the folder you started it in, and a `working_folder` in `SPACE.md` always wins.

A task run has nobody to answer, so a call that asks is held and then declined (see `hold_hours` under [Tasks](#tasks)). Its own files are the exception: a run, and the work it hands on, writes and edits in a working folder that is a files folder without asking, although the default `policies/default.yaml` has `write_file: ask`. A space's or an agent's [`policy.yaml`](#rules-for-a-space-or-an-agent) that says `ask` or `deny` for `write_file` or `edit_file` still counts, and so does a `deny` anywhere. A chat of yours is asked as before, and so is a run in a folder of your own, such as a space's `working_folder`. To let the runs and chats of one space write and edit unasked, give the space a `policy.yaml`:

```yaml
# spaces/job-hunt/policy.yaml
tools:
  write_file: allow
  edit_file: allow
```

This covers every chat of that space, not only tasks, and only inside the folder the chat works in: a write anywhere else, and `shell`, are still asked about. A file a run makes by another tool, such as a command, still needs that tool to be allowed.

The folders are made when first used. They are in Enkidu's home folder but are not Enkidu's own folders in the sense of the [approvals](#approvals): a chat working in one writes there without a forced question, and the policy still decides whether `write_file`, `edit_file` and `shell` ask. A link from a files folder that leads to the rest of the home folder is seen for what it leads to and is asked about as before. A chat working somewhere else is asked about a write in a files folder like any write outside its working folder.

#### The list of files

Enkidu keeps a list of the files in the files folders, so that you can see what agents made and who made it without walking the folders. The files are what counts: a row says where a file is, what kind it is, how big it was, a hash of what it held, and the chat, [task](#tasks) run and agent that made it.

- `write_file` and `edit_file` put a file on the list as they write it. After each turn of a chat that works in a files folder, and when a task run ends, Enkidu also looks at that folder, which adds what a command or another tool made and credits it to that chat or run. Looking at the folders when the service starts and when you list the files adds what you put there by hand and notices what you deleted.
- A file that was there and is gone is listed as `missing`, and comes back to `present` if it reappears. Files in `removed/` and links are not looked at.
- A file two chats touch is credited to the chat that changed it last. A file you put there by hand has no chat.
- Only the latest content is kept in the list, as a size and a hash. There is no history of a file, and nothing cleans old files up.
- A file over 64 MiB is not hashed, as reading all of it at every look would slow the service. It is listed with no hash, and a change to it is noticed by its size and its time.

```
enkidu files                          List the files, newest change first
enkidu files --space work             Only the files in a space's files folder
enkidu files --task digest            Only the files the runs of a task made
enkidu files --state missing          Only files that are present, missing or removed (without it, present or missing)
enkidu files show report/q3.md        Everything known about a file: where it came from, what it holds, when it changed
enkidu files open report/q3.md        Open it with the program your system uses for it
enkidu files rename q3.md q4.md       Give it another name where it is
enkidu files rename q3.md old/q3.md   Move it to another folder of the same files folder
enkidu files describe q3.md "The Q3 report"   Say what it holds, so the list shows it (an empty text takes it away)
enkidu files remove q3.md             Take it away, after asking (--yes does not ask)
```

A file is named by its path in the files folder (`report/q3.md`, or `files/report/q3.md`), by its bare name when no other file has it, or by its id from the list, or the end of one. `remove` moves the file into the `removed` folder of its files folder, with the date and time added to its name, and nothing deletes it from there. `rename` and `remove` only work inside the folder the file is in: a path that leaves it, or that passes through a link, is refused. A name that differs from the old one only in case (`q3.md` to `Q3.md`) renames the file on systems that ignore case, such as Windows, and on Linux it is refused only if a file of that exact name is there. `open` does not open a program or a script (`.exe`, `.bat`, `.ps1`, `.sh` and the like), since opening one would run what an agent wrote; it says where the file is so that you can run it yourself if you trust it. `enkidu tasks runs` shows the files a run made.

## Creating and changing spaces and agents

You can write `SPACE.md` and `AGENT.md` by hand, have a command write them, or ask for it in a chat. The commands and the chat go through the same code, which reads a file back the way a chat would before it saves it, so a change that would leave one unusable is refused.

```
enkidu spaces new work --description "The billing service and its on-call notes." --folder C:\code\billing
enkidu agents new work:reviewer --description "Reviews changes." --tools read_file,shell
enkidu spaces edit work --lead reviewer
enkidu spaces edit work --unset lead
enkidu agents rename work:reviewer checker
enkidu agents remove work:checker
```

An agent of a space is written `space:name`. `new` and `edit` take `--description` and `--instructions`; a space also `--lead` and `--folder`; an agent also `--model`, `--reasoning`, `--tools`, `--delegates-to` and `--delegates-to-spaces`, with lists separated by commas. A folder, agent, tool or space you name must exist.

- `edit` changes only what you name, and leaves the other lines and comments of the file as they are. `--unset` takes a setting out, and may be repeated.
- `rename` keeps the chats, and updates every `lead`, `delegates_to` and `delegates_to_spaces` that used the old name. A name that is taken is refused.
- `remove` asks first (`--yes` skips the question), then moves the folder into `removed/` in the home folder and says what still names it. [`enkidu undo`](#undoing-a-change) moves it back.
- The lead agent, `enkidu`, can be edited but not renamed or removed.
- Your `policy.yaml` files and memory are never written. They move with their folder.

In a chat, say what you want. The agent asks for what it needs to know, then calls `manage`, which shows you the file as it would be and a line for anything that opens more than before:

```
(manage asks for your approval:)
  Create spaces/billing/SPACE.md:
  @@ new file @@
  + ---
  + name: billing
  + description: The user's invoicing service.
  + working_folder: C:\code\billing
  + ---
  +
  + Run the tests before saying a change works.
  Chats of this space can read everything in C:\code\billing without asking.
y = yes, n = no, a = yes, and do not ask about manage again in this chat
?
```

Every call is asked about: neither `a` nor `manage: allow` in a [policy](#approvals) skips the question, and `manage: deny` turns the tool off. Only your own agents have it, not those of a space, and not while doing [handed work](#handing-work-over); one with a `tools` list needs `manage` in it. In a chat of a space it changes only that space and its agents. Instructions it writes can be up to 8,000 characters.

## Undoing a change

Every change made to your memory, knowledge, skills, agents and spaces, by an agent in a chat or by a command, is recorded with what it did to the files. A change an agent made names the chat it came from. The record covers the `memory`, `knowledge` and `manage` tools, the commands above, and a `write_file` or `edit_file` of a file in the home folder that is memory, knowledge, a skill, an agent or a space. It leaves out policies, config, secrets, tasks, custom tools, MCP servers, and anything in a working folder.

```
enkidu changes                       List the changes, newest first
enkidu changes --space work          Only those to a space
enkidu changes --kind knowledge      Only one kind: memory, knowledge, skill, agent or space
enkidu changes --limit 200           Show more than the 50 listed by default
enkidu changes show 3f9a1c2e         Show where a change came from and what it did to the files
enkidu undo 3f9a1c2e                 Show the change, ask, and take it back (--yes does not ask)
```

An id is the last characters of the one listed, at least four. `undo` takes a change back only when what it changed is still as it left it, and checks every file before it writes any:

- A file the change wrote must still hold exactly what the change wrote, so a file you edited since is refused, and so is one that is gone.
- A file or folder the change moved must still be where it put it, and the place it came from must be free.
- A memory line is taken back line by line, so lines saved since stay. It is refused when the line is gone, is there twice, or would take the file past its 6000 characters.
- A path that goes through a link is refused.

A refusal says what is different and, when a later change touched the same files, which one to undo first. It never half undoes: a refused undo changes nothing. Nothing is deleted. A file or folder that a change made is moved into `removed/` in the home folder, under a name with the time and `undone`. An undo is a change of its own, so it appears in the list and can itself be undone, which does the change again. A change is undone once. The [web app](#web-app) lists changes and undoes them too.

## Suggestions

An agent can notice something worth keeping, such as a correction you made that will matter again, and put it in a list instead of changing anything. A suggestion is one change to your memory, knowledge, a skill, an agent or a space: its subject, the reason, the chat it came from and what it would do to the files. Nothing applies until you approve it, and until then an agent does not take what it says as a fact about you. A change you rejected is refused if it is suggested again. When you ask an agent outright to remember or change something, it still asks you at once with `memory`, `knowledge` or `manage`.

```
enkidu suggestions                       List what is waiting, oldest first, with the reason
enkidu suggestions --rejected            List what you turned down
enkidu suggestions --space work          Only those of a space
enkidu suggestions show 3f9a1c2e         Show what it would change, without answering it
enkidu suggestions approve 3f9a1c2e      Show what it would change, ask, and apply it (--yes does not ask)
enkidu suggestions edit 3f9a1c2e --text "..."      Change what it would write (--file, --description too)
enkidu suggestions reject 3f9a1c2e --why "No"      Turn it down
enkidu suggestions review [--space work]        Make the weekly review task, held until you release it
```

Suggestions can also be answered in the [web app](#web-app). In a chat the line `Suggested: <subject>` shows when an agent adds one. Approving applies the change through the same editors as any other and records it, so [`enkidu undo`](#undoing-a-change) takes it back, and `enkidu changes` names the chat it came from.

- **What you approve is what you saw.** A suggestion is stored as a request, and its diff is worked out from the files as they are every time it is shown. Approving sends the fingerprint of the diff you saw. If the files changed since, nothing is written and the new diff is shown.
- **One that no longer fits** the files, such as a document that was moved, is listed with the reason. Edit it or reject it.
- **Only text can be suggested:** a memory line, a document, the steps of a skill, or the description or instructions of an agent or space. Never a model, tools, delegation, a lead or a working folder, policies, secrets or configuration.
- **Limits:** 30 waiting at a time, a subject of one line, and a reason of at most 1000 characters. The same change as one that is waiting or was rejected is refused, whatever its case and spacing.
- **When an agent suggests.** In a chat with you, its instructions say to suggest when you corrected how it works, such as "stop doing that" or "always do this", or said something lasting about yourself that will matter in other conversations, after it has finished what you asked, at most once in a turn, and not to mention it. When you say outright to remember, save or keep something, it uses `memory`, `knowledge` or `manage`, which ask you at once. What waits or was rejected is not in the prompt, so it is not taken for a fact. `suggest` checks instead: the same change again is refused, and when others about the same place (your memory, or one document or skill) wait or were rejected, it first shows the agent those, with your note, marked as not approved. The agent then leaves its own out, rewrites the waiting one, or adds it beside them. A rewritten suggestion keeps its id and shows the new text, so if you had looked at the old one, approving is refused until you have seen the new diff. This rests on the model's judgement, so two that disagree can still both wait.
- **`LEARNING.md`** in your Enkidu folder is yours to write. It starts with a heading and nothing else, which adds nothing to the prompt. Whatever else you put there goes to every chat with you, ahead of the list above and winning over the rules, for example "Never suggest anything about my health" or "Suggest a skill whenever I describe a routine".
Only an agent in a chat you take part in has `suggest`. Task runs, work handed over and sub-agents do not. An agent whose `knowledge:` limits it can suggest only the documents it could write. The default policy allows it, as it changes nothing; `suggest: deny` in a policy turns it off.

The same through the API:

```
GET   /v1/suggestions?status=waiting&spaceId=     waiting, applied or rejected; a waiting one carries diff, problem and shown
PATCH /v1/suggestions/{id}                        {"text": "...", "description": "..."}
POST  /v1/suggestions/{id}/approve                {"shown": "<the shown value of the diff you saw>"}
POST  /v1/suggestions/{id}/reject                 {"note": "..."}
POST  /v1/learning-review?spaceId=                makes the held weekly review task; 201, or 409 when it is there already
```

A waiting suggestion, as the service returned it for a chat that said so twice (shortened):

```json
{"id": "01a28d77-ca52-7c45-ba11-3750098b503d", "kind": "memory", "action": "add", "target": "user",
 "subject": "User drinks green tea only, never black tea", "status": "waiting", "text": "Drinks green tea only; never black tea.",
 "diff": "Add to what is known about the user, in USER.md:\n@@ line 2 @@\n  # About you\n+ - Drinks green tea only; never black tea.",
 "shown": "f43f33add379809230e529af9ddb9a4511add8be87e3c5d410ca875f64b5b531", "problem": null}
```

Approving answers `409 suggestion_changed` with the new diff in the message when the diff differs from the one shown, and `409 suggestion_decided` when the suggestion was answered already.

### The weekly review

Chats are not the only place a pattern shows. `enkidu suggestions review` makes a [task](#tasks) named `learning-review` that looks back over your chats once a week for a correction you made more than once, a job done the same way several times, and a fact about you that keeps coming up, and puts what it finds in the list above. `--space work` makes `work:learning-review` for the chats of that space. Like the [librarian](#tidying-the-knowledge) it is held until you release it (`enkidu tasks release learning-review`), then runs on Mondays at 8:00 in Enkidu's [time zone](#time-zone), skips a Monday missed while the service was off, and stops at $2 a run.

- **What it reads.** The chats changed since the last review that completed, at most 30 days back and 50 chats, newest first, and what you and Enkidu said in them, never what a tool returned. A review of no space reads the chats in no space, and a space's review reads only that space's. Chats made by task runs, by work handed over and by sub-agents are left out.
- **What it can do.** Four tools, whatever agent the task names: `read_chats`, `suggest`, `read_knowledge` and `load_skill`. It cannot write a file, run a command, fetch a page, hand work over or use a server or a tool of yours, because a chat can hold text from a web page and nobody watches the run. It asks you nothing and changes nothing: each suggestion waits in the list, names the chat it came from, and the report says how many were made and how many wait.
- **What it skips.** Anything already in your files, skills or documents, and anything on the list, waiting or turned down. `LEARNING.md` applies to it as to a chat.

On a home with a correction made in three chats and a job done the same way in three others, one run, which cost under a cent on DeepSeek V4.1 Flash, left this in the list. Each suggestion names one of the chats it came from, and the reason names them all:

```
ae3c5649  2026-12-19 15:32  memory     Always write in plain paragraphs, never bullet points or lists  [chat: Explaining index funds]
    Why: In "Sourdough steps" (2026-12-17), "Explaining index funds" (2026-12-15) and "Facts about Lisbon" (2026-12-13) the user each time asked for plain paragraphs and no bullet points, ...
13a4aa2b  2026-12-19 15:32  skill      Skill for the weekly status report  [chat: Tuesday status report]
    Why: In "Tuesday status report" (2026-12-14), "Status report from notes" (2026-12-16) and "Weekly update" (2026-12-18) the same job was asked for the same way each time: three sections Done, Next and Blocked, ...
```

## Tasks

In the [web app](#web-app), **Tasks** lists them, and makes, runs, releases, holds, edits and removes them.

A task is a piece of work for an agent, written down once: a title, what to do, and, if you like, when. It is either **recurring**, with a `cron` time that repeats, or **one-off**, with an `at` time or with no time at all. A task is **held** until it is released, so adding one never starts anything. `enkidu tasks` lists them with their state, when each would next run, and which released one-off task missed its time and will not run by itself.

You never have to edit the files, but you can read them. Releasing, holding and running a task are described [below](#releasing-and-running-tasks). A released task with a `cron` or `at` is started by the service when its time comes, as long as the service is running: [see below](#when-a-timed-task-runs).

A task is one file, `tasks/<name>.md` in the home folder, or `spaces/<space>/tasks/<name>.md` for a task of a space. The front matter says what it is and when, and the text after it is what the agent is asked to do:

```
---
id: 01a26aa5-902f-7ad6-b338-4ec685efa06c
name: report
title: Weekly status report
cron: '0 9 * * 1'
timezone: Europe/London
catch_up: skip
---

Write the weekly status report from the notes in the project folder.
```

| Field | Meaning |
|---|---|
| `name` | Must be the file's name without `.md`: lowercase letters, digits and single hyphens, at most 64 characters |
| `title` | What the task is, on one line, at most 200 characters. Required |
| `agent` | The agent that does it. Without one, the lead agent chooses. A name that no agent has is listed as a problem, and the task is kept |
| `cron` | Five fields (minute, hour, day of month, month, day of week), as in `0 9 * * 1` for every Monday at 9. Makes the task recurring. Quote it, since YAML reads `*` at the start as something else |
| `at` | `yyyy-MM-ddTHH:mm`, or with `:ss`, and no offset: the time one run is wanted. Not together with `cron`. A time that falls in the hour a clock skips forward is taken as just after it |
| `timezone` | The time zone of `cron` or `at`, such as `Europe/London`. Without one, [Enkidu's](#time-zone). Windows' own names, such as `GMT Standard Time`, work on Windows only |
| `catch_up` | For a recurring task, `once` (the default) to run one time for the times missed while the service was off, or `skip` to wait for the next. A task with no `cron` cannot have it |
| `hold_hours` | The hours a run waits for you to answer a question about a call before the call is declined. More than 0 and at most 720, and a fraction such as `0.5` is fine. Without it, 12 |
| `cap_usd` | The most a run may spend, in dollars. More than 0 and at most 100000. See [Spending limits](#spending-limits-on-runs). Without it, a run has no limit of its own |
| `runner` | `claude-code` to have the claude program do the task in a folder, instead of an agent of yours. See [Tasks done by Claude Code](#tasks-done-by-claude-code). Needs `folder`, and cannot have `agent` |
| `folder` | The full path of the folder a `claude-code` task works in. Only for that runner |
| `id` | Kept by Enkidu. It adds the line the first time it reads the file, and a task keeps its state when you rename the file. If you copy a file, remove the `id` line from the copy: until then neither file is used, and `enkidu tasks` names both |

The text must not be empty. A file that cannot be used is left out of the list, with the reason. Fields that are not in the table are ignored.

```
enkidu tasks add report --title "Weekly status report" --prompt "Write it." --cron "0 9 * * 1" --timezone Europe/London
enkidu tasks add tidy --title "Tidy the downloads folder" --prompt "Sort it." --release
enkidu tasks edit report --catch-up skip --unset timezone
enkidu tasks rename report weekly
enkidu tasks remove weekly
```

A task of a space is written `space:name`. `add` and `edit` take `--title`, `--prompt`, `--agent`, `--cron`, `--at`, `--timezone`, `--catch-up`, `--hold-hours`, `--cap-usd`, `--runner` and `--folder`; `add` needs the title and the prompt.

- `add` leaves the task held, unless you add `--release`. An agent you name must exist.
- `edit` changes only what you name, and keeps the other lines and comments of the file. `--unset` takes `agent`, `cron`, `at`, `timezone`, `catch-up`, `hold-hours`, `cap-usd`, `runner` or `folder` out, and may be repeated. A task cannot lose its `runner` and keep its `folder`. A task is made released when it is added, not by editing it.
- `rename` keeps the task's state and history. A name that is taken is refused.
- `remove` asks first (`--yes` skips the question), then moves the file into `removed/` in the home folder. Move it back to undo it. Removing a released task stops it from running.

### Releasing and running tasks

```
enkidu tasks release tidy        Release a task. It starts at once if it has no time
enkidu tasks hold tidy           Hold it: no new run starts
enkidu tasks run tidy            Run it now, whether it is held or released
enkidu tasks release-all         Release every held task
enkidu tasks runs tidy           List its runs, newest first, with the chat of each
```

- **A run is a chat.** It is made in the task's space, with the space's working folder (else a folder of its own among the [files](#where-agents-keep-what-they-make)), and is named after the task's title. It is answered by the `agent` the task names. Without one, it goes to the lead agent (or the space's lead), which is told to do the task itself, and to hand it on with `delegate` only where it clearly belongs to another agent or a space. Work handed on from a run opens with the task's title and prompt as you wrote them, so the agent that receives it is held to your words. The message says to do what the task asks and no more, that nobody is watching, and that the run's last message is its report, which reaches your phone if one is paired, so a reminder needs no file. `enkidu tasks runs` and `GET /v1/tasks/{name}/runs` give the chat of each run, so you can read what happened, or carry on in it, and the [files](#the-list-of-files) the run made. A task that names an agent there is not is left to the lead agent.
- **Release** starts a task with no time (no `cron` and no `at`) at once. A task with a time is recorded as released and starts when its time comes, and the answer says when that is. Releasing a task that is released already does nothing, so it does not run twice. Releasing a one-off task that is done runs it again.
- **Release-all** releases the tasks that are held, and leaves the done ones. At most two runs go at once; the others wait their turn, shown as `queued`. A run that is waiting for your answer is not one of the two, so it holds nothing up. Once you answer, it carries on straight away, so for a while more than two can be going.
- **Hold** stops new runs. A run that is going finishes, and a one-off task is then done, or held again with the reason.
- **Run** works on a held task too. It leaves a recurring task's state as it is. A one-off task that runs well is done, so running it again takes another `run` or `release`.
- **A one-off task that went without something is held, not done.** When you declined one of its run's calls, or a call or a question got no answer in time, the run is `completed`, its reason says what it went without, and the task goes back to held. A question you chose not to answer does not count. A recurring task keeps its state.
- **Two runs of one task never overlap.** A run asked for while one goes is recorded as `skipped`, with the reason.
- **A one-off task that fails** goes back to held, so that you release it again when ready. Its newest run says why, in `enkidu tasks` and in `enkidu tasks runs`. A recurring task keeps its state after a failed run.
- **If the service stops** while a run goes, the run is recorded as `stopped`, and the chat is kept.
- **A call that needs your approval waits for you, for a while.** The question is asked in the run's chat, which you open to answer it (`enkidu chat --resume <chat>`, or the answer call in the [API](#api)). If nobody answers within the task's `hold_hours` (12 by default), the call is declined with "Nobody answered in time", the question is recorded as expired, and the agent goes on without it. The agent is told, so it can say what it could not do, and the run's reason says how many calls were declined. Nothing is allowed because time ran out. This holds for work the run hands on to other agents as well. A chat you start yourself waits as long as it takes, as before.
- `enkidu approvals` lists every question that is waiting, led by the end of its id, with its task, when it was asked and when it is declined, and `enkidu tasks` marks a task with a question waiting.
- **A run can [ask you something](#when-it-asks-you).** An agent in a task run, and the agents it hands work to, has the `ask_user` tool, and a sub-agent does not. The run is told to use it only for what nobody but you can say and it cannot go on without, and that it waits as long as `hold_hours` (12 by default). The question is held like a call that needs approval: `enkidu approvals` lists it as a `question`, the run is not done while it waits, and it is answered with `enkidu answer <id> <words>`, where the id is as listed or at least 4 characters of its end, by carrying on with the run's chat, in the [web app](#web-app), in [Telegram](#telegram), or with the answer call in the [API](#api). The words go to the agent as your answer, and a question can be left unanswered (`/skip` in the chat, a button in Telegram, `no` in the API), which the agent is told. If nobody answers in time the agent is told that and goes on, the run's reason says how many questions went unanswered, and a one-off task is held rather than done.

#### Spending limits on runs

The daily limit can be set in the [web app](#web-app) under **More → Settings**.

Task runs are unattended, so what they spend can be limited. Two limits stop a run, and neither applies to a chat you start yourself, nor to a run's chat once the run has ended and you carry on in it:

- **`cap_usd` in a task file** is the most one run of that task may spend, with everything it hands on to other agents counted in.
- **`caps.daily_usd` in `config.yaml`** is the most all task runs together may spend in a local day:

```yaml
caps:
  daily_usd: 5
```

A limit can be kept only when the price of a call is known, which it is for OpenRouter, Claude models and the models of [Anthropic's API](#anthropics-api) that Enkidu has a price for, and not for those of the [other providers](#other-providers). A run with a limit of its own, or that runs while `caps.daily_usd` is set, is stopped before its first call to such a model, with the reason `The model openai:gpt-x has no known price, so a limit on what runs spend cannot be kept with it, and this run was stopped.` A run with no limit at all goes on.

The limits are checked before each call to the model, so a run goes over its limit by at most one call. A run that reaches its own limit, or the day's, is recorded as `stopped` with the reason, such as `This run has spent $0.000446, which is its limit of $0.000001, so it was stopped.`, and a one-off task goes back to held. Once the day's limit is reached, any run that would start is recorded as `skipped` with the reason, until the next day begins. A change to `cap_usd` applies from the next call, and one to `config.yaml` once the service is started again.

What a run spent is on the run, in `enkidu tasks runs` and as `costUsd` in the API. It is what OpenRouter charged. A Claude model reports no price, so its calls count at an estimate from the tokens at Claude's list prices, which is not what a subscription is charged. The estimate takes input that was not read from the cache as written to it, which is dearer, so it errs high. A call to [Anthropic's API](#anthropics-api) counts at the list price, which is what it costs. A call whose price is not known counts for nothing, so a model that reports none, and is not Claude, cannot be limited. The check that stops a run is made before each call of the run's own model; the titles and summaries that `model.cheap` makes for a run's chat are not checked, and count only if their price is known, so keep `model.cheap` on OpenRouter if you limit runs.

In a chat, say what you want. The agent calls `manage`, which shows you the file as it would be, and says whether the task starts released or held. A task made released with no time starts at once.

#### Tasks done by Claude Code

A task with `runner: claude-code` and a `folder` is done by the `claude` program (Claude Code, installed and signed in as for the [Claude models](#claude-models)) instead of by an agent of yours:

```
enkidu tasks add tidy-repo --title "Tidy the repo" --prompt "Remove the unused usings and run the tests." --runner claude-code --folder C:\Dev\Projects\Shop --cap-usd 2 --release
```

- **It works in the folder, under your own Claude Code settings.** The program is started there with your prompt, and reads that folder's `.claude/settings.json`, your user settings and your own MCP servers, as it does when you run it yourself. Enkidu's confinement, tools and agents do not apply to it, and the task has no `agent`. The model is whatever your Claude Code uses.
- **It is kept from Enkidu's keys.** The program reads what is in its folder without asking, so a task whose folder holds the folder with your keys and vault, or lies in it, is not run. That rules out your whole home folder. The program is also told never to read that folder, and any key or vault password in what a job writes to its chat is replaced. A command you approve in a job is not confined, so approve only what you understand.
- **Its questions come to you as the other tasks' do.** When the program wants permission for a call that its settings do not already allow, Enkidu holds the question in the run's chat: `enkidu approvals` lists it, and you answer in `enkidu chat --resume <chat>` or through the [API](#api). It waits for the task's `hold_hours` (12 by default), and the program is told to wait as long. After that, or when you answer no, the call is declined and the program goes on without it. A call you declined is not asked about again. A call your settings allow is not asked about at all.
- **A limit becomes the program's budget.** The program is given `--max-budget-usd` with the smaller of the task's `cap_usd` and what is left of `caps.daily_usd` today. A job that spends it is recorded as `stopped`, as is any run that reaches a [spending limit](#spending-limits-on-runs). What the program reports it cost is recorded at list price, so it counts toward the limits but is not shown as a charge in `enkidu usage`.
- **The run's chat shows what was done.** The prompt, the program's words, each tool call with its result, and the final reply are in the chat, and the run shows the cost. Stopping the turn in the chat, or the service, ends the program.
- **A job that fails goes back to held,** like any one-off task, with the reason: a limit reached on the account, a program that is not installed (`claude.path` in `config.yaml`), or a program that ended without a result.

### When a timed task runs

The service looks at its released tasks about once a minute, or sooner if one is due sooner, and starts a run for each one whose time has come. The run is made as for `enkidu tasks run`, and it records the time it was due, which `enkidu tasks runs` shows.

- **Recurring tasks** run at each time their `cron` gives, in the task's `timezone` or [Enkidu's](#time-zone). They keep going until you hold them. A run does not change the task's state.
- **One-off tasks with an `at`** run once at that time, and are then done, or held as above. If the service was not running at that time, the task runs as soon as the service is up again.
- **Missed times.** A recurring task whose times passed while the service was stopped runs once for them, as soon as the service is up again, or not at all if it has `catch_up: skip`.
- **Time that passed before a release is not owed.** A task released after its time has passed does not run for it: a recurring one waits for its next time, and a one-off task with an `at` already gone does not start by itself, and the answer says so. `enkidu tasks run` runs it whenever you want.
- **Allowing a reminder late.** When the agent asks whether it may make or change a task, and the task's time passes before you say yes, the task still runs: it starts as soon as you do.
- **A new released task cannot be given a time that has passed**, and a released one cannot be moved to one: it is refused with the time it is now where the task runs.
- **Holding** a task stops its runs, and the times it was held for are not made up when it is released again.
- **A run never overlaps the one before it.** If a time comes while the last run is still going, it is recorded as `skipped`.
- The service has to be running for any of this. It is started by the first command you run, or at login if you turn that on (see [Starting at login](#starting-at-login)), and `enkidu stop` ends it. It makes a task released only if you asked for it to run ("every morning at 8, summarize my inbox"), and leaves it held if you only asked for it to be added. Like [spaces and agents](#creating-and-changing-spaces-and-agents), every call is asked about, and in a chat of a space it changes only that space's tasks.

## Handing work over

The lead agent can pass a task to another agent, or to a space, and use what comes back. Ask it about something that belongs to a space and it can have the space's lead look into it there, with the space's instructions, memory, skills and working folder:

```
> What happened to invoice 42 in billing?
I'll check with the billing space about invoice 42.
(delegate {"space":"billing","task":"Please tell me what happened to invoice 42: its current status, whether i...)
(reviewer is working on it in the space billing, in chat c648ea75)
```

The work is done in a chat of its own, linked to yours. The one who gets it sees only the task, not your conversation. Your chat shows the call, any question that needs your [approval](#approvals), named after the agent that asks, and then the answer your agent makes of the result:

```
(memory asks for your approval, for writer:)
  Add to what is known about the user, in USER.md:
  @@ line 2 @@
    # About you
  + - Deploys on Fridays.
y = yes, n = no, a = yes, and do not ask about memory again in this hand-off
?
```

Here `a` covers only the rest of that hand-off. To read every step it took, resume the linked chat with `enkidu chat --resume <id>`; you can carry on in it, under that agent's own rules.

Who can hand to whom:

| Who | May hand work to |
|---|---|
| The lead agent, `enkidu` | Every other agent and, outside a space, every space. A `delegates_to` or `delegates_to_spaces` list in its file narrows that |
| Any other agent | What its `delegates_to` and, outside a space, its `delegates_to_spaces` name, and nothing without them |

Inside a space the agents are the space's own and yours, and work never leaves for another space.

A space is given to its lead, unless an agent is named with it: one of the space's own, `enkidu`, or one the caller could hand to anyway. Work handed to a space is done in its `working_folder`, and otherwise in the folder of your chat. An agent that may hand work over is told the name and description of each one it can reach, and nothing else about them, so write descriptions that say what belongs where.

`delegate` runs without asking unless a [policy](#approvals) says `ask` or `deny`, and every call the other agent makes is still checked, never under looser [rules](#rules-for-a-space-or-an-agent) than the caller's. Work can be handed on at most three deep, at most ten times for one message of yours (sub-agents included), and one at a time. Cancelling the reply, or stopping the service, ends the handed work too.

## Sub-agents

An agent can give one job to a sub-agent: itself, starting with an empty conversation. It suits work that means reading a lot to say a little, such as searching many files, because only the answer comes back to your chat, and what was read is not sent to the model again with every later message. You can ask for one, or the agent may start one itself (trimmed):

```
> Have a sub-agent find out which files in logs/ mention a timeout, and tell me.
(spawn {"task": "Search the folder \"logs/\" ...)
(a sub-agent is working on it, in chat 5590c92d)
(shell asks for your approval, for a sub-agent:)
  Run in C:\Users\you\work, and stop after 120 seconds:
  Select-String -Path "logs\*" -Pattern "timeout|timed out|time out"
y = yes, n = no, a = yes, and do not ask about shell again in this sub-agent
? y
Two files in `logs/` mention a timeout: `logs/day2.log` and `logs/day5.log`.
```

- It is the same agent: the same instructions, memory, space, working folder, model and reasoning level, under the same [rules](#approvals). It sees only the task, not your conversation.
- It has the agent's tools except `spawn`, `delegate`, `manage`, `memory` and `knowledge`.
- Its questions come to your chat. `a` covers only the rest of that sub-agent, and what you answered `a` to in your chat does not carry over to it.
- Starting one is not asked about unless a [policy](#approvals) says `ask`, and `spawn: deny` turns it off.
- One runs at a time, and one message of yours can lead to at most ten sub-agents and [hand-offs](#handing-work-over) together. Cancelling the reply ends it.
- Its calls are counted in [usage](#usage) under the agent. Its chat is kept, to be read with `enkidu chat --resume <id>`, and goes when your chat is deleted.

## Models

Each message is sent to the model together with the earlier messages of its conversation. They leave your machine for the provider of the model: OpenRouter and the host it passes them to, or the provider you named in the model id.

Model ids are written as `provider:model`. `openrouter` is followed by the model's id on OpenRouter, `claude` by one of the [Claude models](#claude-models), `anthropic` by the id Anthropic gives the model, and the [other providers](#other-providers) by the id the provider gives the model. To use other models than the built-in ones, choose them in the [web app](#web-app) under **More**, then **Settings**, which applies them at once and writes them to `config.yaml`. Or set them in that file yourself and stop the service so that it reads it again:

```yaml
model:
  default: openrouter:deepseek/deepseek-v4.1-flash
  cheap: openrouter:deepseek/deepseek-v4.1-flash
  images: openrouter:google/gemini-2.5-flash-image
  speech: openrouter:openai/whisper-large-v3-turbo
  reasoning: off
```

`default` answers your messages. `cheap` is for small jobs on the side: it makes the web searches and the chat titles. `images` [makes pictures](#making-pictures) and `speech` [writes out what you say](#speaking-instead-of-typing); both must be OpenRouter's.

Some models reason before they answer, and the reasoning is billed as part of the reply. Without a `reasoning` line, the built-in model is asked to skip it, to keep costs low, and every other model does as it does by itself. `off` asks all models to skip it, and some refuse such a request. `default` leaves all of them alone, including the built-in one.

### Provider keys

`enkidu providers` lists the providers and says for each whether its key is set, and where: in `secrets.env`, or in an environment variable, which wins over the file. A provider that needs no key says so. Keys are stored by the service in `secrets.env`, which only you can read, and no command and no API call ever shows a key again.

```
enkidu providers                    # list
enkidu providers add openrouter     # asks for the key without showing it; asks first before replacing one
enkidu providers remove openrouter  # asks first
```

The [web app](#web-app) stores and removes keys under **More → Models and providers**.

A key is stored under the name of its provider; `enkidu providers` shows the name of each. To set a key from a script, pipe it in: `echo $KEY | enkidu providers add openrouter --key-stdin --yes` (`--yes` replaces a key that is stored already). A key set in an environment variable cannot be changed or removed with these commands; change it where it is set and restart the service. A key is 8 to 512 characters of plain ASCII, with no spaces and no quotes.

### Other providers

Besides OpenRouter, these providers are asked directly, over the chat API of OpenAI that all of them speak. Store the key of the one you want with `enkidu providers add <provider>`:

| Provider | Model ids start | Key | Asked at |
|---|---|---|---|
| OpenAI | `openai:` | `OPENAI_API_KEY` | `https://api.openai.com/v1/` |
| Gemini | `gemini:` | `GEMINI_API_KEY` | `https://generativelanguage.googleapis.com/v1beta/openai/` |
| Mistral | `mistral:` | `MISTRAL_API_KEY` | `https://api.mistral.ai/v1/` |
| Groq | `groq:` | `GROQ_API_KEY` | `https://api.groq.com/openai/v1/` |
| xAI | `xai:` | `XAI_API_KEY` | `https://api.x.ai/v1/` |
| DeepSeek | `deepseek:` | `DEEPSEEK_API_KEY` | `https://api.deepseek.com/` |
| Ollama | `ollama:` | none | `http://127.0.0.1:11434/v1/` |

What to know before you use one:

- **They are not yet tried against the real services.** The code is tested against stand-ins that answer as the providers' documents say they do, and `enkidu providers` says so for each. Expect to meet differences, and report them. OpenRouter is the one that has been used.
- **Models are listed by id only**, when the provider's key is set (Ollama is listed when it is running: at its default address it is given a second to answer, and one that did not is asked again after a minute). A provider's list says nothing of the size of a model's context, its price or whether it takes images or tools, so `enkidu models` shows none of them. Pictures are sent to every model of these providers, and the model refuses them if it cannot read them. A chat uses a model of these providers when you start it with `enkidu chat --model <provider>:<model>`, or as `model.default` in `config.yaml`. Models that do not chat, such as embeddings, speech and image makers, are left out of the list by words in their ids.
- **The size of the context is not known**, so a long chat is summarized at a standard length, which may be too long or too short for the model.
- **No price is known.** These providers do not say what a call cost, so `enkidu usage` shows their cost as `unknown` beside the tokens, and their calls count for nothing toward [spending limits](#spending-limits-on-runs). A run that has a limit, or that runs while the daily limit is set, is therefore stopped when its model is one of these, with the reason. A task without a limit runs on them when `caps.daily_usd` is not set.
- **Reasoning levels are not offered**, and one is sent only if you set `model.reasoning` to a level, as `reasoning_effort` to OpenAI and Gemini and not at all to the others. A model that does not reason refuses it, so leave `model.reasoning` out if your default model is one of those.
- **Caching is the provider's own.** Enkidu marks no part of the request for a cache, as it does for Anthropic's models on OpenRouter.
- **Titles and summaries** are made by `model.cheap`, which is an OpenRouter model unless you change it. While the provider of `model.cheap` has no key, the model of the chat itself makes them, whatever its provider. `web_search` needs `model.cheap` on OpenRouter, as before: chosen while the service runs, one that is not makes a search fail, and one that is, where the service started without, adds the tool at the next start.
- **Where they are asked at** can be changed, to a proxy or to an Ollama on another computer, with `ENKIDU_<PROVIDER>_URL` set before the service starts, such as `ENKIDU_OLLAMA_URL=http://othercomputer:11434/v1`. The key is sent to that address.

### Anthropic's API

Anthropic's models can be asked directly with your own API key, from the [Console](https://console.anthropic.com). Store it with `enkidu providers add anthropic` and its models are listed as `anthropic:<model>`, such as `anthropic:claude-opus-5-5`. This is not the [Claude models](#claude-models) of the `claude` program, which use a Claude Code sign-in: nothing here reads that sign-in, and a key stored here is not passed to the program.

- **It is not yet tried against the real service.** The code is tested against a stand-in that answers as Anthropic's documents say it does, and `enkidu providers` says so. OpenRouter is the one that has been used.
- **The list comes from Anthropic**, with the size of each model's context, whether it takes images and which reasoning levels it accepts. Reasoning is asked for only when you choose a level, as adaptive thinking at that effort. A model that always thinks does so whatever you choose, and `off` sends nothing.
- **Its price is known.** Anthropic's API does not say what a call cost, so Enkidu works it out from the tokens at the list prices of the models it has in a table, with cached input and cache writes counted at their own prices. `enkidu usage` shows that, and [spending limits](#spending-limits-on-runs) can be kept with these models. A model that is not in the table, such as one released after this version, is not priced, and a run with a limit is stopped when it uses one. The table is Anthropic's list of 2026-11, and prices that Anthropic changes are not followed.
- **Caching is asked for** on the instructions and on what a run has already sent, which Anthropic bills at a quarter more than plain input the first time and a small part of it after.
- **What the model thought before it called a tool** is kept in memory for the run, and sent back with the tool's answer, as Anthropic requires. If the service is stopped in the middle of a run of tool calls, the next call of that run is sent without it, and Anthropic may refuse it.
- **Where it is asked at** can be changed with `ENKIDU_ANTHROPIC_URL`, as for the [other providers](#other-providers).

### Claude models

If the `claude` program of Claude Code is installed and signed in, `claude:opus`, `claude:sonnet` and `claude:haiku` are listed beside the OpenRouter models, and a chat can use them like any other, including pictures. Enkidu finds the program by itself on your `PATH`, in `~/.local/bin` or in `~/.claude/local`. If it is somewhere else, name it in `config.yaml`; a `.cmd` file cannot be used, so name the `claude.exe` or `claude` itself. Models the program accepts that are not listed can be added too. Stop the service so that it reads the file again:

```yaml
claude:
  path: C:\Users\you\.local\bin\claude.exe
  models: [claude-fable-5-2]
```

How it works, and what to know before you use it:

- Enkidu starts the program for each reply and talks to it, as you would at a terminal. The conversation so far is written to a session file under `state/claude/`, which the program is told to resume and which Enkidu deletes after the reply. The file's format is Claude Code's own, so a later version of the program could read it another way; it was checked with version 2.1.337. It does not read Claude Code's sign-in or send anything to Anthropic itself: the program signs in as it always does, with your subscription or whatever its environment gives it. Variables such as `ANTHROPIC_API_KEY` that Enkidu is started with are passed on to the program, so a key set for it is used. If the program is signed out, the turn fails with `provider_auth`: run `claude` in a terminal and sign in.
- This is meant for your own use on your own computer. Whether a subscription may be used through a program you give to others is for Anthropic's terms to say, not Enkidu.
- Nothing of your Claude Code setup reaches the model: beside Enkidu's instructions and your messages it gets only the program's short note of where the program runs, its name and the date, and Enkidu tells it that the folder and shell named there are not the ones its tools use. The program runs in an empty folder under `state/claude/` with its tools, skills, memory, settings and `CLAUDE.md` files switched off, and the variables that a running Claude Code leaves for the programs it starts are removed.
- Enkidu's tools work on Claude models as on any other, with the same approvals and policy, and a picture a tool returns reaches the model too. The program is shown the tools' schemas by a local MCP endpoint of the service at `/mcp`, which lists them and runs none: when the model calls one, Enkidu ends the program, runs the call itself and starts it again with the result. The endpoint takes only a token made for the reply being made, which stops working when the reply ends. The API's token does not open it, and its token does not open the API. The program's own tools stay switched off. If the program cannot reach the endpoint, the reply fails with `provider_error` instead of the model answering as if it had no tools.
- No prices are recorded for Claude replies, as a subscription is not billed by the token, and `enkidu usage` shows tokens only. The tokens are recorded, and so is an estimate at Claude's list prices, which counts toward the [spending limits](#spending-limits-on-runs) of task runs. No reasoning levels are offered, and a request to skip reasoning is ignored. The context length is not known, so a long chat is summarized at a standard length.
- Each reply costs about a thousand tokens of the program's own instructions, and the tools' schemas, besides the chat.
- A reply that fails because of the account, such as a limit reached or no credit, ends the turn with `rate_limited` or `insufficient_credit` and Claude's own words. Enkidu does not try again by itself.
- If the program is not installed, `enkidu models` marks the Claude models `[not installed]` and a turn on one fails with `provider_not_installed`.

### Choosing a model

In the [web app](#web-app), the name in the message box is the chat's model, and **More → Settings** sets the default.

Each chat can use its own model and reasoning level, and keeps them when you resume it. `enkidu models` lists what OpenRouter offers, and the models of the other providers whose key is set, with the context length, the prices in US dollars per million tokens sent and written, and the reasoning levels the model allows, as far as the provider says:

```
enkidu models                  The first 50 models
enkidu models claude sonnet    Models whose id or name holds every one of the words
enkidu models --limit 200      More than 50
enkidu chat --model <id>       Start a chat on a model: the whole id, or its id without openrouter:
enkidu chat --model <id> --reasoning high
```

```
openrouter:deepseek/deepseek-v4.1-flash  1M  $0.0503/$0.48  reasoning: off,low,high,max  [default]
```

Inside a chat, `/model` shows the choice. At a terminal it then offers the models as a list you move through with the arrow keys and search by typing, followed by a list of the levels the model allows. Typed forms work everywhere, and are the only forms when input is a pipe:

| Typed | Effect |
|---|---|
| `/model` | Show the model and level; at a terminal, pick them from lists |
| `/model sonnet` | Choose the model if the words fit one, otherwise list the ones that fit (15 at most) |
| `/model <id> high` | Choose a model and a level together |
| `/model low` | Change only the level |
| `/model default` | Go back to the model's own level |

A new model or level is used from the next message. Choosing another model puts the level back to the model's own, unless the same command names one. A chat that never chose a model uses `model.default` from `config.yaml`, and a level it never chose is `model.reasoning`, then what the model does by itself.

The levels are `off`, `low`, `medium`, `high`, `xhigh` and `max`, whichever provider serves the model. A model offers the ones it accepts. Some always reason and cannot be turned off, and some do not say which levels they accept, so only their own default can be chosen. Models that cannot call tools are not listed, because a chat could not use them. A model whose provider has no key set is listed with `[no key]`, and a Claude model without the program with `[not installed]`. The list is fetched from OpenRouter, which needs no key for it, and kept for an hour. When a refresh fails the last list is used until it can be fetched again.

A request that meets a passing problem, such as a rate limit or a server error, is tried up to four times, as long as nothing of the reply has arrived. A reply that stays silent for five minutes is given up. The service records each call to a model, with the model it asked for and the tokens and cost OpenRouter reports, in its database; see [Usage](#usage).

**Caching.** A reply to a long chat sends the same start again each time: the instructions, your files, the tools and the chat so far. Most OpenRouter models, such as DeepSeek's and Gemini's, keep that start in a cache by themselves and bill the repeated part at a lower price. Anthropic's models do so only when a request says where the part to keep ends, so for a model whose id starts `anthropic/` each step of a reply marks the end of the system message, which stands for the tools before it too, and the end of the last message. The next step then reads all of that from the cache and pays full price only for what is new. Nothing is set up, and the cached share is the `cached` column of [`enkidu usage`](#usage). A chat of one short message gains nothing, since the provider caches only a start of a few thousand tokens or more, and a cache entry is kept for about five minutes. Changing `ENKIDU.md`, `USER.md`, a memory or a skill, or the first message of a new day (the date is in the prompt), makes the next request pay to write the cache again. A title, a summary and a search are sent once and carry no mark, and neither does a request to any other model: Gemini's, for one, cost about five times more per call in a check with the marks than without them.

To send the requests through a proxy or another server that speaks the same API, set `ENKIDU_OPENROUTER_URL` to its base address before the service starts. Your key is sent to that address. The other providers have their own variable, `ENKIDU_<PROVIDER>_URL`; see [other providers](#other-providers).

## Usage

The [web app](#web-app) shows these figures under **More → Usage**.

Every call to a model is recorded: each step of a reply, the title of a chat, a summary of earlier turns, a web search, a picture, and writing out and tidying what you say. A row holds the chat, the turn when there is one, the agent that owns the chat, the model, the tokens sent and received, the tokens the provider served from its cache, and the cost the provider reported.

```
$ enkidu usage --by purpose
By purpose, 2026-11-07 to 2026-12-06
        calls   input  output  cached      cost
reply       8  21,612     401  15,232   $0.0016
search      2   2,817      32       0   $0.0142
title       2     252      14       0  <$0.0001
total      12  24,681     447  15,232   $0.0158
```

`--by` is `day` (the default), `agent`, `model`, `chat` or `purpose` (`reply`, `title`, `summary`, `search`, `image` or `speech`). Without `--since` the last 30 days are counted, today included. `--since 7d` counts the last seven days, and `--since 2026-11-01` counts from that day. A day is a day in Enkidu's [time zone](#time-zone).

Things to know:

- A call whose cost the provider did not report, such as one to a model on the `claude` program, has no price. A sum that holds one is of the priced calls, with the others counted beside it, as in `$0.2400 (+11 calls not priced)`, and is `unknown` when no call in it has a price. Its tokens are still counted. The status line of a chat shows its cost only when every call of it has a price.
- A call for which the provider reported no usage at all leaves no row. A reply that failed or was cancelled before the provider reported its usage is not counted.
- What was spent stays counted when a chat is deleted. The chat then has no title in the list by chat.
- The calls of the lead agent are listed under its name. An agent whose folder you removed is listed without a name.
- Cached tokens are the part of the input that the provider served from its cache, which it bills at a lower price. They are already in the input column. See [Caching](#models) for when a model uses one.

## Starting at login

Timed tasks run only while the service does, so you can have it start when you log in:

```
enkidu startup on        Start the service when you log in
enkidu startup off       Stop doing so
enkidu startup status    Say whether it is on, and what is run
```

It is off unless you turn it on.

**On Windows**, `on` adds one value, `Enkidu`, to your own Run key (`HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run`), which needs no administrator rights, and `off` removes it. What Windows runs at login is `enkidu status`, which starts the service if none is running and shows a console window for a moment; the service itself has no window. If you move or reinstall enkidu, `status` says that the value runs another copy, and `on` points it at this one. The service reads the same home folder and settings as one started by hand, so a `ENKIDU_HOME` that you set only for one terminal is not seen at login: set it for your user account if you use one.

**On Linux**, `on` writes a systemd user unit, `~/.config/systemd/user/enkidu.service` (or under `XDG_CONFIG_HOME`), runs `systemctl --user daemon-reload` and `enable`, and starts the service unless one that you started yourself is running (two services cannot share a home folder; that one carries on, and the next enkidu command after `enkidu stop` starts it through systemd). This needs no administrator rights, only systemd's user manager, which a login session has. The unit runs this enkidu with the home and config folders that this enkidu uses, written into it, so a unit made for one install is not used for another: a command that finds no service running starts one through systemd only when the enabled unit is the one `on` would write now, and starts one itself otherwise. If you move or reinstall enkidu, `status` says that the unit runs another copy, and `on` writes it again.

The unit restarts the service after a crash, 10 seconds later, and gives up after 5 failed starts in 5 minutes, such as for a config that is not valid; it does not restart a service you ended with `enkidu stop`. `off` disables the unit and removes the file, and leaves a service that is running to run until `enkidu stop`. Systemd starts the service with its own small environment, not your shell's, so keys set as environment variables in your shell are not seen: store them with `enkidu providers add`, which writes them to `secrets.env`, where the service always finds them.

Without lingering, systemd starts a user's services when the user first logs in and stops them with the last session. To have the service run from boot and keep running after you log out, which is what a server needs, turn lingering on once: `sudo loginctl enable-linger <user>`. `enkidu startup on` and `status` say whether it is on. Over ssh you need a normal login (not `su` or `sudo -u`), so that `systemctl --user` can find the user's session.

## Run on a server

A Linux server (a VPS, say) runs enkidu as an ordinary user of its own. On a new one with `apt`, such as Debian or Ubuntu, open ports 80 and 443 in your provider's firewall and run one command as an administrator, giving it the name the [web app](#web-app) is to have:

```
curl -fsSL https://github.com/Harsh-Moriya/enkidu/releases/latest/download/setup.sh | sudo sh -s -- app.example.com
```

It ends with an address and a code. Open the address on your phone and type the code. Then, in the app under **More**, store your provider key in **Models and providers** and set your [time zone](#time-zone) in **Settings**. Nothing else has to be typed on the server.

Point a DNS record for that name at the server, before or while the command runs. Where the name does not reach the server yet, the command says so and waits, and only then turns on HTTPS, since a certificate asked for too early is refused and tried again only after a while. It gives up after about half an hour, and can be run again. Should it not see a name that already points there, press Ctrl+C and run it again with `--no-wait`.

The command takes the steps below, installs a [browser](#a-browser) for the model, then turns on starting at boot and the web app. Add `--no-browser` after the name to leave the browser out. A server with less than 4 GB of memory and no swap also gets a 4 GB swap file, where 8 GB of disk are free. Your ssh keys reach the new user, so `ssh enkidu@server` logs in for the commands. They work from your own login on the server too: `enkidu status` there runs as the user `enkidu`, through `sudo`, in the folder you are in if that user can use it and else in its home. Run it again to update enkidu or to get a new code. It is for a server that does not run enkidu yet: where one runs under another user, it would set up a second one beside it. To bring everything over from that one, see [Moving to another computer](#moving-to-another-computer).

### By hand

Without the web app, or to take one step at a time. As an administrator, one command prepares the server:

```
curl -fsSL https://github.com/Harsh-Moriya/enkidu/releases/latest/download/server-setup.sh | sudo sh
```

It installs `bubblewrap` for the [sandbox](#sandbox) where `apt` is there (on Ubuntu 24.04 and later it also loads the [AppArmor profile](#ubuntu-2404-and-later) that lets it work), creates the user `enkidu` with no password (it can log in only with a key), turns on lingering for it so that its service runs from boot and when nobody is logged in, and adds the ssh keys of the administrator who ran it to the user's `~/.ssh/authorized_keys`. It does not install enkidu. It can be run again: what is done is left alone and only a key that is not there is added. By hand it is these three commands and a copy of your key (plus, on Ubuntu 24.04 and later, [three for AppArmor](#ubuntu-2404-and-later)):

```
sudo apt install bubblewrap                          For the sandbox, recommended
sudo adduser --disabled-password --gecos "" enkidu   The user the service runs as
sudo loginctl enable-linger enkidu                   Keep its services running when nobody is logged in
```

Replace `server` below with the address or `~/.ssh/config` name of the server. Then, on the server as the `enkidu` user, [install it](#install-and-update) and turn on startup:

```
ssh enkidu@server
curl -fsSL https://github.com/Harsh-Moriya/enkidu/releases/latest/download/install.sh | sh
exit
ssh enkidu@server                           Log in again, so that ~/.local/bin is on the PATH
enkidu startup on                           Write the unit and start the service
enkidu providers add openrouter             Store a key; it asks without showing it
enkidu                                      Chat, over this ssh session
```

The unit runs the program where it is when you turn startup on, so it stays in `~/.local/bin`; run `startup on` again if you ever move it. To update, run the install command again as the `enkidu` user: it saves a backup, stops the service, replaces the program and starts the service again. Everything the service keeps is in `~/.enkidu` on the server, and its keys in `~/.config/enkidu/secrets.env`, which are not on your computer.

To run a build of your own instead, publish it (`dotnet publish src/Enkidu -c Release -r linux-x64 -o publish`), copy the folder over with `scp -r publish enkidu@server:enkidu`, and run `~/enkidu/enkidu` from there.

To give the agent a browser there, see [A browser](#a-browser).

Each install is independent: the server has its own chats, tasks and keys. Do not run the service on the server as `root` or as your own user with other things in it; give it its own user so that the files agents can reach are only its own, and the sandbox adds to that.

## Use the service on a server from your computer

Instead of logging in to the server, run enkidu on your own computer and have it talk to the service there, over ssh. Every command works as it does against a service on your computer: chats, tasks, approvals, models, providers and files.

```
enkidu --remote enkidu@server                  Chat with the service on the server
enkidu --remote enkidu@server tasks            Any command
export ENKIDU_REMOTE=enkidu@server             Or name the server once, for every command
enkidu --remote "" status                      The service on this computer, whatever ENKIDU_REMOTE says
```

The server is whatever `ssh` accepts: a host, `user@host`, or a name from your `~/.ssh/config`, which is the place for a port, a key or a jump host. It must work without a question: enkidu runs `ssh` with `BatchMode=yes`, so log in with a key (and `ssh-agent` if it has a passphrase), and connect once by hand first, so that the server's host key is known. It uses the ssh that is installed on your computer (OpenSSH, which Windows 11 includes), and no library.

Each command runs `enkidu remote-endpoint` on the server, which starts the service there if it is not running and says where it listens and what its token is, and then forwards a port of your computer to it for as long as the command lives. `stop` forwards nothing: it runs `enkidu stop` on the server, which returns once the service's process has ended. Nothing is opened to the network: the service still listens on the server's own loopback address only, and the token travels only inside the ssh connection. If enkidu is not on the server's path for a command run over ssh, it is looked for in `~/.local/bin`, where the install script puts it. From anywhere else, say where it is: `--remote-program ~/enkidu/enkidu` (or `ENKIDU_REMOTE_PROGRAM`), or link it onto the path with `sudo ln -s /home/enkidu/enkidu/enkidu /usr/local/bin/enkidu`. The service and your enkidu must be the same version, and a service of another build is named when it is used.

A few things differ, because the service is not on your computer:

- A chat is not given the folder you are in, which means nothing there. It works where the service puts it, in the files folder, or in a space's folder. `--folder` of `enkidu spaces` and `enkidu agents` is a folder on the server.
- `enkidu files open` makes a copy of the file in your temporary folder and opens that, and says so. Changes to the copy do not go back. Programs and scripts are not opened, as before.
- Pictures with `/image`, knowledge files and the saved chat of `enkidu chats export` are files on your computer, as they always were.
- `enkidu stop` stops the service on the server and waits for it to go. The next command starts it again, through systemd where `startup on` was run there.
- `enkidu serve` and `enkidu startup` work on one computer only and refuse `--remote`: run them on the server.

If the ssh connection drops while a chat is open, the chat says that it lost the connection. The service goes on with what it was doing, and `--resume` brings the chat back.

## Web app

The service can also be used from a browser, such as the one on your phone. You can chat and manage your chats, choose their model, run skills, send and get files, answer what is asked of you, manage your tasks, spaces, agents, knowledge and files, answer suggestions, undo changes, set up providers, the vault and Telegram, change settings, permissions, MCP servers, custom tools and memory, see what was spent, download a backup and be notified. Adding a space's working folders, hooks and skills is still done on the server.

It is off until you give it an address:

```
enkidu web on app.example.com    Serve the web app at that name (--port for another port than 47319)
enkidu web pair                  Make the code that adds a device
enkidu web devices               List the devices that can sign in
enkidu web remove "My phone"     Remove one and sign it out
enkidu web status                Say where it is served
enkidu web off                   Stop serving it
```

A browser signs in only over HTTPS, so the name has to be yours and lead to the server. On a server with apt, one command sets up HTTPS for it, run as an administrator once a DNS record points the name there:

```
curl -fsSL https://github.com/Harsh-Moriya/enkidu/releases/latest/download/web-setup.sh | sudo sh -s -- app.example.com
```

It installs [Caddy](https://caddyserver.com) from Caddy's own apt repository, which gets and renews the certificate, and writes `/etc/caddy/enkidu.caddy`, which forwards the name to `127.0.0.1:47319`. A second word names another port, the same one you give `enkidu web on`. It stops without changing anything if another web server holds port 80 or 443, keeps the other sites of a Caddy that is there, and opens both ports in `ufw` if that firewall is on. A firewall at your provider, such as a network security group on Azure, is yours to open. It can be run again, such as for another name.

To serve HTTPS with something else, have it forward to `127.0.0.1:47319`, which is the only address enkidu listens on for the app, pass the name on as the `Host` header and add the visitor's address to `X-Forwarded-For`. To try the app on the computer the service runs on, use `enkidu web on localhost` and open `http://localhost:47319`. `on` and `off` restart the service, which stops a reply in progress. With `--remote`, the commands work on the server.

**To add a device**, open the address on it, run `enkidu web pair`, type the code, give the device a name and confirm with your fingerprint or screen lock. On a computer with no fingerprint reader, the system's PIN does as well. The device makes a [passkey](https://passkeys.dev), and only its public half is kept. The code works once, for 10 minutes, and five wrong guesses end it. A passkey belongs to the name it was made for: after you change the address, add each device again.

**A computer with no passkey** can be added with a passphrase instead: open the address on it, press **Set a passphrase instead**, type the code and a passphrase of at least 12 characters, twice. That browser keeps a key of its own, and the passphrase is taken only from it, so nobody else can try to guess it. Only a slow hash of the passphrase is kept, and five wrong tries stop that computer for 15 minutes. If you forget it, or clear the browser's data, add the computer again with a new code. A passphrase can be typed into a site made to look like yours, which a passkey cannot, so use a passkey where the computer has one.

**What it does.** On a phone a bar of icons floats at the foot of the screen, for Today, Chats, Tasks, Spaces and More; on a computer the same places stand down the side.

- **Today** shows what waits for you, with when a call is declined if nobody answers, how many [suggestions](#suggestions) wait, what is running, which tasks come next and what finished today.
- **Tasks** lists your [tasks](#tasks) by where they stand: released with the next time, held, and done. A task's page runs, releases or holds it, edits, renames or removes it, and lists its runs, each with its chat. **New task** makes one, with its schedule chosen from plain fields, or written as cron. A new time is in your phone's time zone unless you change it.
- **Spaces** lists your [spaces](#spaces), and **New space** makes one.
- **More** leads to **Suggestions**, **Changes**, **Knowledge**, **Files**, **Memory**, **Agents**, **Skills and tools**, **Removed**, **Settings**, **Models and providers**, **Permissions**, **Accounts**, **Vault**, **Telegram**, **Telegram notifications**, **Usage**, **Server** and **This phone**. This phone has the device's notifications, light or dark, the devices that can sign in, with removing another one, and signing out.
- **Suggestions** lists what waits and what you rejected. One shows why it was made and what it would change, and you approve it, edit it and approve, or reject it. An approval is of what is on the screen: if the files changed since, you are shown how it reads now. The weekly review is set up from here.
- **Changes** lists what was changed, of one kind if you like. One shows where it came from and what it did to the files, and [undoes](#undoing-a-change) it.
- A [space](#spaces)'s page has its chats, its tasks, its agents, its knowledge and files, and its suggestions and changes. From there you start a chat in it, or open its settings: description, instructions, lead agent and folder on the server, and rename or remove it.
- **Agents** lists the [agents](#agents). One shows its instructions, model, reasoning, tools and whom it may hand work to, to change, rename or remove; the lead agent can only be changed. A new one works everywhere or in one space.
- **Knowledge** lists the [documents](#knowledge) of a space, or those in none. One is read as written text, and can be edited, moved or retired; **New document** writes one, and **Set up the librarian** makes the weekly tidying task.
- **Files** lists what [agents made](#the-list-of-files) and what you put in the files folders, by space or from tasks, with the missing and removed ones apart. A file can be saved or shared, described, renamed, moved within its files folder or removed.
- **Removed** lists the files, tasks, tools, agents, spaces, skills and knowledge documents that were moved aside, by kind. One shows where it goes back to and the start of what it holds, to restore or delete for good, and all of them can be deleted at once. A task comes back on hold, and restoring a tool takes the passkey. What was removed before this page existed goes back outside every space. Nothing is cleared by itself.
- **Skills and tools** lists [skills](#skills), [your tools](#custom-tools) with whether you have trusted them, and [MCP servers](#mcp-servers) with whether they run. From a chat's menu it lists what that chat can use. Skills are changed on the server.
  - **Add an MCP server**, or open one, to say the program or address it is, the variables or headers it is given and the values of the secrets they name, and whether it may use the network. **Try it** starts it and lists its tools. A secret that is stored is never shown.
  - **Add a tool**, or open one, to write what it does, the program it runs and its script, what the model gives it, the secrets it is given and whether it may use the network. Saving does not approve it: it still asks before its first use, and again after a change.
  - **Written by Enkidu, not installed** lists tool folders among its [files](#files). Open one, read every file, fill in its secrets and **Install** it. What is installed is what you were shown: if it has changed since, you are asked to read it again. Replacing a tool of the same name moves its folder, with everything in it, into `removed/` in the home folder, and files that only it had are not carried over.
  - A folder Enkidu wrote with the name of an installed tool, after it, is that tool's **update**: it is offered on the tool, not in that list. It shows the lines each file would lose and gain, whether it asks for a key or the network the tool does not have, and what Enkidu wrote about why in the notes of `TOOL.md`. **Update** takes your passkey, keeps your keys and moves the old version to **Removed**. It counts as approving the new version when you had approved the old one and it asks for no more; otherwise its first use asks. Outside the sandbox a tool runs with your rights, so read the lines before you update.
- **Models and providers** lists the providers with where their [keys](#models) stand, and the models that can be used now. A provider's screen stores or removes its key, which is never shown.
- **Accounts** connects your [Google](#google-account) and [Microsoft](#microsoft-account) accounts, and lists the [servers you signed in to](#signing-in-to-a-server) and signs out of them.
- **Vault** lists the [sign-ins](#password-vault) by site and username, and adds, replaces and removes them. No password is shown.
- **Telegram** stores the bot's token, makes a [pairing](#telegram) code and turns Telegram off.
- **Telegram notifications** sets up the [bot that only sends](#a-second-bot-that-only-sends): its token and pairing, what it sends, and a test message.
- **Usage** shows what the models were asked and what it cost, for the last 7 or 30 days or since a day, by day, agent, model, chat or purpose.
- **Memory** shows the notes that go with prompts: `USER.md`, `ENKIDU.md`, `LEARNING.md` and the memory of each space and agent. Each is read and changed as a whole, and a save is a [change](#undoing-a-change) you can undo. If an agent wrote to the file while you had it open, your save is refused rather than written over it.
- **Settings** sets the default model, the model for small jobs and the reasoning, each applied as it is chosen, and the [daily spending limit](#spending-limits-on-runs), the folder a chat works in and the [time zone](#time-zone). All of them apply without a restart.
- **Permissions** sets what each tool may do, Allow, Ask or Never, [everywhere](#approvals) or for one [space or agent](#rules-for-a-space-or-an-agent). A rule applies from the next tool call, and only its line of the file is changed. What is always asked about is still asked about.
- **Server** shows the version, sandbox, address, port and home folder, and downloads a [backup](#backup-and-restore). The port, the sandbox, the address and the path to Claude Code are set in `config.yaml` on the server, where the service is also stopped and the web app turned off or on.
- Lists your chats, searches what was said in them, and starts one with an agent, in a space if you like. Older chats, and the older messages of a long chat, are read as you scroll to them.
- Shows a reply as it is written, and what each tool did: a tool's line opens what it was given and what came back. A reply can be stopped, and a message sent while one is being written waits its turn.
- A chat's menu (**⋮** at its top) renames it, exports it as a Markdown file, archives it or deletes it for good. Archived chats are listed under **Archived**, from where they can be brought back.
- Holding a chat in the list, or right-clicking it, renames, archives, exports or deletes it without opening it. Held so, a message offers **Copy**, **Select text** and, where the browser can, **Share**. A row of the other lists offers what its own screen does: restore or delete for good what was removed; describe, move or remove a file; run, release, hold or remove a task; remove a tool, an MCP server, a document or a vault sign-in; reject a suggestion; rename or remove an agent or a space; and undo a change. To do the same to several, press **Select** at the top of a list, or choose it for a held row: chats are archived or deleted, removed things restored or deleted for good, tasks released, held or removed, files, tools and documents removed, and suggestions rejected. What cannot be done to one of them is named, and the rest are done. The browser's own menu is left only on fields, commands and codes. An iPhone does not report a hold, so there this takes a computer.
- The name in the message box is the chat's [model](#models): press it for another one, or for how much it reasons. The top of the chat says how full the model's context is, and **Make room in the context** in the menu sums up the earlier turns.
- Write `/` to run a [skill](#skills) of the chat's space.
- Puts a call that needs a yes, or a [question](#when-it-asks-you), in its chat and on Today, including those of tasks. A question shows its options to tap, with a place for your own words; what you write in the message box of a chat that asks is the answer too. Once answered it is one line of the chat. Answering one anywhere takes it away everywhere. On a phone a chat says when something waits elsewhere.
- On a phone it shows one screen at a time. On a computer Today has three columns and the list stays beside the chat; `Enter` sends, `Shift+Enter` starts a line and `Ctrl+K` searches.

A reply is shown without any HTML in it, and a picture in it is a link, so that nothing is fetched from elsewhere. While the app is in the background it stops following the chat, so what the chat asks then comes as a notification, and to [Telegram](#telegram) if you have paired it.

**Files** go both ways.

- [Speak](#speaking-instead-of-typing) into the message box with the microphone in it.
- [Make a picture](#making-pictures) with the plus in the message box, or just ask for one.
- Attach them with the plus in the message box, or on a computer drop them on the chat, up to 20 MB each. Each is saved in `received/` in the chat's working folder, as files sent over [Telegram](#telegram) are, and the message says where, so the agent can use it, such as to put a picture in a document. A PNG, JPEG, GIF or WebP picture goes with the message too, for the model to see if it can, up to 8 to a message, and one over 5 MB is made smaller for that; the saved file stays whole.
- A file the agent sends with [`send_file`](#approvals) shows in the chat, where you can save it, or share it to another app where the browser can do that for its kind. Ask for it, such as "send me the report". The app keeps its own copy under `state/sent`, so it stays as it was sent, and is removed with the chat. A copy is made only while a device is signed in.
- **Files** in the chat's menu lists what was made in the chat, a task run's included, and what you sent to it.
- Pressing a file's name, or a picture, opens it over the screen, with **Save** and **Share**; the phone's back gesture closes it. Pictures and PDFs can be enlarged with two fingers, or on a computer by double-clicking or with `Ctrl` and the wheel. A PDF is drawn in the browser, its pages one under another; one that needs a password can only be saved. Text, Markdown and CSV files are shown as text, a page and a table, up to their first megabyte or 1,000 rows. Other kinds are only saved.

**Notifications** reach a phone or computer while the app is closed. Turn them on for a device from the card on Today or under More, and let the browser allow them. They are sent for:

- a call that needs a yes, or a question: at once when a task run asks it, and for another chat when nothing is showing the chat, or when the last thing showing it leaves;
- a task run that ends;
- a finished reply to a message you sent from the app, when nothing is showing the chat.

A call has **Yes** and **No** on its notification; pressing the notification itself opens the chat, where **Yes, for this chat** is. A question is answered in the chat. A call that was answered elsewhere in the meantime says so when you press. Nothing pops up on a device while the app is on its screen. All of them are sent as urgent, so that a sleeping phone gets them at once; if they still come late, lift the battery limits the phone puts on the browser.

Notifications show the command or the question. With **Show what is asked** off they say only that something waits or finished, and have no Yes or No. A notification travels through the push service of the device's browser (Google's, for Chrome), encrypted so that only the device can read it, so the server has to be able to reach that service over HTTPS. A device stops being sent anything when you sign it out or remove it, and when its sign-in runs out. A task's report counts as having reached your phone when a notification or Telegram took it, so with both on you get both.

**To keep it as an app**, press **Add it** on Today when the browser offers it, or use the browser's own "Add to Home screen".

**Your passkey again.** On a computer with a passphrase, that is what is asked. Storing or removing a provider key or a vault sign-in, storing either Telegram bot's token, making a pairing code, turning either bot off, downloading a backup, changing the daily spending limit or a permission rule, saving, removing or trying an MCP server, signing in to one or out of it, connecting, changing or disconnecting the Google or Microsoft account, saving, installing, removing or restoring a custom tool, and making or changing a task that [Claude Code does](#tasks-done-by-claude-code) (in its form, or by allowing an agent's request) need the device's passkey or passphrase once more, so that a sign-in that was stolen cannot do them. One confirmation covers 5 minutes; a backup asks each time, and a pairing code is shown only within those 5 minutes, though it can be sent to the bot for the 10 it lasts. The service refuses these without it, whatever the app does. Everything else a signed-in device can do, it can do without: it can chat, approve commands, make and release other tasks, run a Claude Code task that is there already and change agents and spaces, so remove a lost device at once. A command you approve is not held to any of this, and nor is an answer given in the terminal or in Telegram.

A device stays signed in for 30 days after it was last used, and signing out signs out every tab of that browser. `enkidu web remove` signs it out at once, which is what to do about one that is lost. Attempts to sign in are limited for each visitor's address.

The app has a listener of its own, which never accepts the service's token, and the service's own listener never accepts a sign-in. The address is kept as `web` in `config.yaml`, with `domain` and `port`.

## Backup and restore

```
enkidu backup                       Save enkidu-backup-<date>-<time>.zip in the folder you are in
enkidu backup --output ~/backups    Or in that folder, or under that file name
enkidu restore <file.zip>           Put a backup in place of this computer's home folder
enkidu restore <file.zip> --replace Set the home folder that is there aside first
enkidu move                         Save it all, keys too, and leave this computer off
enkidu move --cancel                Let it start here again
```

The [web app](#web-app) downloads a backup under **More → Server**. Restoring is done with the command.

A backup is a zip of the home folder (`~/.enkidu` or `ENKIDU_HOME`): your settings, `ENKIDU.md` and `USER.md`, agents, spaces, skills, tools, knowledge, tasks, the files agents made, the images sent in chats and the files sent to the web app, and the database with every chat and the usage, as one consistent copy made while the service goes on. It holds `backup.json` too, which says which enkidu made it and with which version of the database.

What it leaves out:

- **Keys.** The API keys, the service's token and the key that notifications are signed with live in the config folder (`secrets.env`), apart from the home folder, and are never in a backup, nor is the [vault](#password-vault); only a [move file](#moving-to-another-computer) holds them, sealed with a code. After a restore on another computer, store the keys again with `enkidu providers add` and the sign-ins with `enkidu vault add`; a new token is made when the service first starts. A new notification key is made too, and each device takes it up the next time the app is opened on it.
- What only a running service needs: its logs, its lock and record, and the state of the `claude` program.
- Links, which are not followed out of the home folder, and the folders that a space or a chat works in outside it. Restore names those that are not on the computer.

A zip is not encrypted, and holds your chats and files, so keep it as private as they are.

`enkidu backup` saves the file where you run it, so with `--remote` the server's home folder is saved on your computer:

```
enkidu --remote enkidu@server backup --output ~/backups
```

`restore` works on this computer only, and only while no service is using the home folder, so run `enkidu stop` first. It checks the whole of the file before it changes anything: a file that is not a backup, one made by a newer enkidu than this, and one with names that would reach outside the home folder are refused. If the home folder already holds data, it stops and says so; with `--replace` that folder is moved beside it to `<home>-before-restore-<date>-<time>`, and is never deleted by enkidu. The next enkidu command starts the service on the restored home.

A backup says which folders it was made in: the home folder, and the folder of the user enkidu ran as. Where the new ones are named differently, as after a move from `/home/harsh` to `/home/enkidu`, restore renames them in the folder each chat works in and in the `working_folder` settings and `mcp.yaml` files. What you, your agents and the model have written is left as it is. Between Windows and Linux nothing is renamed, since neither has the other's folders, and restore says so. A backup made before 1.4.0 does not say where it was made, and is put back as it is.

### Moving to another computer

`enkidu move` takes everything to another computer, and leaves the one you ran it on off. It works between any two computers that run enkidu 1.4.0 or later:

1. On the old computer, `enkidu move` writes `enkidu-move-<date>-<time>.zip` in the folder you are in (`--output` names another): a backup, and your keys (`secrets.env`, the [vault](#password-vault) and your [sign-ins](#signing-in-to-a-server)) sealed with a code. **Write the code down: it is shown once and kept nowhere.**
2. Then it stops the service, turns off starting at boot and notes that this computer was moved. No command starts it from then on, so that tasks and Telegram do not run twice.
3. Copy the file to the new computer and run `enkidu restore <file>` there, as the user that runs enkidu, adding `--replace` if it already has data. It asks for the code before it changes anything. Keys that were there are renamed and kept beside the new ones.

**To a new server, one command on each side.** From your own computer:

```
ssh enkidu@old '~/.local/bin/enkidu move --output ~/move.zip'
scp enkidu@old:move.zip .
scp move.zip admin@new:
```

Here `admin@new` is the login the new server came with, such as `ubuntu`. Point your name's DNS record at the new server, then on it:

```
curl -fsSL https://github.com/Harsh-Moriya/enkidu/releases/latest/download/setup.sh | sudo sh -s -- app.example.com move.zip
```

This is the [setup of a server](#run-on-a-server) with the file added. It asks for the code at the start, restores the file once enkidu is installed, and waits for the name before it turns on HTTPS. It restores only onto a server with no chats of its own. If it is interrupted after the restore, run it again without the file.

Then remove the copies of the file. Signed-in phones stay signed in where the new server takes over the old one's name.

If you change your mind, or lose the code: `enkidu move --cancel` lets the old computer start again (`enkidu startup on` turns starting at boot back on), and `enkidu move` can be run again for a new file and code. A key that is set only in an environment variable is not in the file.

## When something is wrong

If Enkidu does not start, or something of yours stopped working, ask it what is wrong:

```
enkidu doctor         Say what is wrong. Changes nothing
enkidu doctor --fix   Repair what can be repaired, asking before each change
```

Neither needs the service. Both look at the computer they run on, so `--remote` is refused: for a server, log in and run it there.

As **broken** it reports a config or policy file that cannot be used; a `secrets.env`, `vault.yaml` or `accounts.json` that cannot be read, by line number and never by content; a skill, agent, space, task, [custom tool](#custom-tools), document or MCP server that is left out; a database that is damaged or was written by a newer version; an [extension](#extensions) that cannot be loaded; and a sandbox that is required and cannot be had. As a **warning** it reports a default file that is gone, a working folder that is not there, `shell`, `write_file` or `edit_file` set to `allow`, and on Linux an `enkidu.service` other than the one `enkidu startup on` writes. It exits with 1 when something is broken. A custom tool that takes the name of a built-in one is reported by a running service, not here.

`--fix` repairs these:

- A broken `config.yaml` or policy file gets back the copy that last worked, kept under `state/last-good/` and taken as the service starts and as a setting or rule is saved. With no copy, `config.yaml` and `policies/default.yaml` get the default. A space's or agent's `policy.yaml` is then left as it is, since removing it would loosen its rules.
- The broken file is kept beside the repaired one as `<name>.broken-<date>-<time>`, and the lines that change are shown before the question. The copy can be older than your last edit by hand, so read them.
- A default file that is gone is made again.

The rest is for you to fix. Files you wrote are never rewritten, and the database is never repaired in place: restore a [backup](#backup-and-restore) with `enkidu restore <file.zip> --replace`.

## Telegram

In the [web app](#web-app), **More → Telegram** stores the bot's token, makes the pairing code and turns Telegram off.

The service can answer you in Telegram, from a bot of your own. It polls Telegram for your messages, so a server needs no open port.

1. In Telegram, talk to [BotFather](https://t.me/BotFather), send `/newbot`, and copy the token it gives you.
2. Run `enkidu telegram setup`. The token is asked for without being shown (`--token-stdin` reads it from a pipe). Enkidu checks it with Telegram, stores it in `secrets.env` as `ENKIDU_TELEGRAM_TOKEN`, and prints a code.
3. Within ten minutes, send `/pair <code>` to your bot from a private chat. That chat is the only one the bot answers. Messages from any other chat are dropped, and the log says only that one was.

```
enkidu telegram                  Show the bot, whether a chat is paired, and what is wrong if anything is
enkidu telegram setup            Store the token, and make a code to pair a chat
enkidu telegram pair             Make a new code. The chat that sends it takes the place of the paired one
enkidu telegram off [--yes]      Remove the token and forget the paired chat
```

What you can do in the paired chat:

- Send a message to talk to Enkidu. It goes to the current chat, which is the lead agent's chat that the first message starts. A reply shows that Enkidu is typing, and the answer arrives when it is done, in pieces of at most 4,096 characters.
- Reply to one of the bot's messages to carry on with the chat that message came from. That chat becomes the current one.
- A chat that Telegram starts, like one from the CLI on [another computer](#run-on-a-server) that sends no folder, works in `files/chat` in the home folder, so that its shell has somewhere to start. To use another folder, set it under **Settings** in the [web app](#web-app), or set `chats.working_folder` in `config.yaml` to its full path:

  ```yaml
  chats:
    working_folder: /home/you/projects
  ```

  A chat in a space keeps working in the space's folder.
- Replies and task reports are shown with Telegram formatting: bold, italics, `code`, code blocks, links, bullets and headings come through, and a table is shown as code. A call that needs approval shows what it would run in a code block. If Telegram will not read the formatting of a message it is sent again as plain words.
- Send a photo, with a caption if you like, to give the model an image. The model of the chat has to take images.
- Send a file, such as a document or a voice message, of up to 20 MB (the most a bot may download). It is saved in `received/` in the chat's working folder, beside any of the same name, and the agent is told where. The caption is your message; without one the agent asks what to do with it. The agent reads text files, PDFs and images with `read_file`; other kinds, such as Word and Excel files, need a tool that can read them.
- Ask for a file, such as "send me the report", and the agent sends it with [`send_file`](#approvals), of up to 50 MB (the most a bot may send).
- `/new` starts a new chat, `/chats` lists recent ones as buttons to switch to, `/stop` stops the reply being written, `/tasks` lists the tasks with their state, when each runs next, what was missed and how each last ran, `/run <task>` runs one now, `/files` lists the ten files that changed last in the [files folders](#files) and sends the one you tap, `/pending` puts again what is waiting for your answer, and `/help` lists the commands. Typing `/` in the chat shows them as a menu.
- A question from a [task run](#tasks) arrives as its own message too, naming the task and when it goes unanswered, with a button for each option it offers and one to leave it unanswered. Where more than one can be chosen, each press marks an option, and **Answer** sends them. Or reply to the message: your words go to the agent, and the message's button then says **Answered**. A reply that is too long, or to a question that is over, is not an answer and goes on to the chat as any reply does. A question in the chat you are writing to comes the same way, and there the next thing you write answers it, without a reply. A photo or a file is a message as ever, and waits until the question is settled.
- A call that needs your [approval](#approvals) arrives as its own message with **Yes**, **Yes, for this chat** and **No** buttons. It comes at once when it is a task run's, or a chat you have been writing to from Telegram. For any other chat it comes only when no client is following the chat, such as a terminal showing it, and when the last one leaves with the question still open. When the question is settled, here or anywhere else, or runs out of time, its buttons are replaced by one that says how. The message names the task, or the chat unless it is one you have been writing to from Telegram, and says when the call is declined if nobody answers.
- When a task's run ends, a message says how it went: the task, whether it is done, failed, stopped or skipped, why when there is a reason, what the agent last said (cut short) and the files it made. The files it wrote in a [files folder](#files) follow as documents, up to 10 of them; one over 50 MB, one that is empty and any past the tenth are named and left out, and one the run already sent with `send_file` is not sent again. So a scheduled task that writes a report gets it to your phone with nothing more said in its prompt. Reply to the message, or to one of the files, to carry on in the run's chat. Only runs that end while the bot is paired are reported, and one that ended while the bot could not reach the service is reported once it can. A report that cannot be sent just now, such as without a network or while you have blocked the bot, is tried again until it arrives. One that Telegram refuses as a message is given up, so that later ones still reach you, and so is a question it refuses, which goes on waiting for an answer in the terminal. Each run keeps whether its report reached your phone, or why not, which [`check_enkidu`](#approvals) reads.

Only one program may receive a bot's messages. If another one does, or the bot has a webhook set, `enkidu telegram` says so and the bot goes on when it stops. Telegram can read the messages that go through it, so keep to what you are content for it to hold. Whoever controls the paired chat can use everything Enkidu is allowed to do, so keep that account safe.

The token is kept out of logs and out of what commands and tools see. It is not in a [backup](#backup-and-restore), so after a restore run `enkidu telegram setup` again. `ENKIDU_TELEGRAM_TOKEN` in the service's environment wins over the file; then `enkidu telegram setup` and `off` cannot change it. `ENKIDU_TELEGRAM_ADDRESS` sends the bot's requests to another address than `https://api.telegram.org`, such as a stand-in for Telegram.

### A second bot that only sends

A second bot of your own can put messages on your phone without reading any. Set it up in the [web app](#web-app) under **More → Telegram notifications**:

1. Make another bot with [BotFather](https://t.me/BotFather) and store its token there. It has to be a bot other than the one that chats with you.
2. Press **Pair a chat** and send `/pair <code>` to the new bot from your private chat, within ten minutes. The bot reads what is sent to it only while that code waits. Afterwards nothing written there is read or answered, so it is no way into Enkidu.

It sends:

| Switch | What arrives |
|---|---|
| **When you ask for it**, on | What the agent sends with [`notify_user`](#approvals), when you asked to be told something |
| **Task reports**, on | The report of each run that ends, with its files and a link to its chat. The chat bot leaves these out while this is on, so a report comes once. If Telegram turns this bot away, such as for a revoked token or because you blocked it, the chat bot sends the report instead and the page says why. It cannot be replied to: open the link and carry on in the app |
| **Approvals and questions**, off | That a call waits for your approval or a question for your answer, where, and a link to the chat. What is to be run or asked is read and answered in the app. It comes for a task run, and for a chat that nothing is following |

The links are there when the [web app](#web-app) has an address. **Send a test message** shows that it works, and **Turn off** removes the token and the pairing. The token is kept as `ENKIDU_TELEGRAM_NOTIFY_TOKEN` in `secrets.env`, is kept out of logs and of what commands and tools see as the other token is, and is not in a [backup](#backup-and-restore). The variable of that name in the service's environment wins over the file. The two bots are set up and turned off apart from each other.

## Run the service in the foreground

```
dotnet run --project src/Enkidu -- serve
```

The service prints where it is listening and runs until you press Ctrl+C or send it a stop request. Only one service can use a home folder at a time.

`dotnet run --project src/Enkidu -- --version` prints the version.

## Files

The first run creates what is missing and never overwrites your edits.

| Location | Contents |
|---|---|
| `~/.enkidu/config.yaml` | Settings, all commented out until you change them. A file from an earlier version does not list the newer ones |
| `~/.enkidu/USER.md`, `~/.enkidu/ENKIDU.md` | Facts about you, and your instructions. Both are sent to the model with every message, and an edit applies to the next one |
| `~/.enkidu/skills/<name>/SKILL.md` | Your skills (see [Skills](#skills)) |
| `~/.enkidu/tools/<name>/TOOL.md` | Your custom tools, each with the script it runs (see [Custom tools](#custom-tools)) |
| `~/.enkidu/mcp.yaml` | Your MCP servers (see [MCP servers](#mcp-servers)) |
| `~/.enkidu/agents/<name>/AGENT.md` | Your agents, and the lead agent in `agents/enkidu` (see [Agents](#agents)) |
| `~/.enkidu/knowledge/<folder>/<name>.md` | Your knowledge documents, also under `spaces/<name>/knowledge` (see [Knowledge](#knowledge)) |
| `~/.enkidu/agents/<name>/MEMORY.md` | What that agent has learned, made when it first saves something (see [Memory](#memory)) |
| `~/.enkidu/spaces/<name>/` | Your spaces: `SPACE.md`, `MEMORY.md` and the space's own `skills/`, `agents/`, `tasks/`, `tools/` and `knowledge/` (see [Spaces](#spaces)) |
| `~/.enkidu/tasks/<name>.md` | Your tasks, one file each (see [Tasks](#tasks)) |
| `~/.enkidu/files/`, `~/.enkidu/spaces/<name>/files/` | What agents make where no working folder was chosen (see [Where agents keep what they make](#where-agents-keep-what-they-make)). What is in them is [listed](#the-list-of-files); a file taken away is moved into the `removed` folder of the files folder, which nothing deletes |
| `~/.enkidu/removed/` | The folders of removed spaces and agents, the files of removed tasks, and the folders of custom tools that were removed or replaced from the web app, each named with the time it was removed. Nothing deletes them by itself: the web app's **Removed** page restores or deletes them |
| `~/.enkidu/policies/default.yaml` | What tools may do without asking (see [Approvals](#approvals)). A `policy.yaml` beside a `SPACE.md` or `AGENT.md` [adjusts it](#rules-for-a-space-or-an-agent) |
| `~/.enkidu/state/` | Database, lock file, the running service's address and process id, and logs (JSON lines, one file per day, the latest 14 kept). Each run of a custom tool and each start and call of an MCP server is logged with its name, space, how it ended and how long it took, never with its arguments or output |
| `~/.enkidu/state/tool-output/` | The whole of each tool output too long to give the model. Nothing deletes these yet |
| `~/.enkidu/state/attachments/` | The pictures attached to messages, in one folder per chat. Deleting a chat deletes its folder |
| `~/.enkidu/state/sent/` | The copies of files sent to the [web app](#web-app), in one folder per chat. Deleting a chat deletes its folder |
| `~/.enkidu/state/claude/` | The empty folder the `claude` program runs in, and, while a reply is made, files holding the system prompt and the conversation |
| `%APPDATA%\enkidu\secrets.env` (Windows) or `~/.config/enkidu/secrets.env` (Linux) | Secrets as `NAME=value` lines without quotes: the generated API token and your provider keys, which [`enkidu providers`](#provider-keys) sets. You need not edit it |
| `vault.yaml` beside `secrets.env` | The sign-ins of the [vault](#password-vault), passwords included, which [`enkidu vault`](#password-vault) sets |

The environment variables `ENKIDU_HOME` and `ENKIDU_CONFIG_DIR` move the two folders, and `ENKIDU_API_TOKEN` takes the place of the token in the file. Two home folders on one computer each need a port of their own: a command that finds another home folder's service on its port says so and does nothing, `stop` included.

To use another port, set it in `config.yaml`:

```yaml
service:
  port: 47318
```

A running service keeps its port until you stop it. Until then the chat and `stop` still reach it, and the chat says which port it is on.

A running service picks up a token changed in `secrets.env` at once. A token in `ENKIDU_API_TOKEN` is read when the service starts, so stop the service before changing it.

## API

The service listens on `127.0.0.1` only, and every request needs the API token.

PowerShell:

```powershell
$token = (Select-String -Path "$env:APPDATA\enkidu\secrets.env" -Pattern '^ENKIDU_API_TOKEN=(.+)$').Matches[0].Groups[1].Value
curl.exe -H "Authorization: Bearer $token" http://127.0.0.1:47318/v1/status
```

Linux shell:

```bash
token=$(grep '^ENKIDU_API_TOKEN=' ~/.config/enkidu/secrets.env | cut -d= -f2-)
curl -H "Authorization: Bearer $token" http://127.0.0.1:47318/v1/status
```

```json
{"version":"0.1.0+d64ef01e0b22ea09731990b3502686c14f5f103f","apiVersion":1,"processId":888,"sandbox":{"mode":"auto","network":false,"available":true,"reason":null,"limits":true,"memoryMb":2048,"processes":512},"home":"/home/sam/.enkidu"}
```

| Request | Result |
|---|---|
| `GET /v1/status` | `200` with the version, API version, process id, `home` (the home folder the service serves), `timeZone` (the `id` of the [time zone](#time-zone) kept, whether it is `set`, and the time there `now`) and `sandbox`: the global `mode` and `network`, whether it is `available` and the `reason` when not, whether `limits` apply, `memoryMb` and `processes` |
| `PUT /v1/timezone` | `200` with the time zone now kept, as in the status. Body: `{"timeZone": "Europe/London"}`, or `null` to go back to the computer's. `400` for a name that is no time zone |
| `POST /v1/service/stop` | `202`, then the service shuts down |
| `GET /v1/telegram`, `DELETE /v1/telegram` | `200` with whether the [Telegram](#telegram) bot has a token (`configured`, and its `source`), its user name, whether a chat is `paired`, the `pairing` code while one is valid (the web app is given it only within 5 minutes of its passkey), and a `problem`. DELETE removes the token and the pairing. The token is never returned |
| `PUT /v1/telegram/token` | `200` with the status after the token `{"token": "..."}` was checked with Telegram and stored. `400` for a text that is no token or one Telegram does not accept, `502` when Telegram cannot be reached, `409` when the token comes from the environment |
| `POST /v1/telegram/pairing` | `200` with a new six-digit pairing code in the status. `400` while there is no token |
| `GET /v1/telegram/notifications`, `DELETE /v1/telegram/notifications` | `200` with the [bot that only sends](#a-second-bot-that-only-sends): `configured`, `source`, `bot`, `paired`, `pairing`, `problem` as for the chat bot, and whether it sends `whenAsked`, `reports` and `approvals`. DELETE removes its token and pairing |
| `PATCH /v1/telegram/notifications` | `200` with the status after `{"whenAsked": true, "reports": false, "approvals": true}`, any of which may be left out |
| `PUT /v1/telegram/notifications/token` | As for the chat bot's token, and `400` for a token of the chat bot |
| `POST /v1/telegram/notifications/pairing` | `200` with a new pairing code in the status. `400` while there is no token |
| `POST /v1/telegram/notifications/test` | `200` once a test message was sent. `400` while no chat is paired, `502` when Telegram did not take it |
| `GET /v1/notices` | A server-sent event stream of what happens in the service, described under the table |
| `GET /v1/runs?endedAfter=<time>` | `200` with the runs of every task that ended after the time, oldest first, each with its task's name. `400` for a time that is not one |
| `GET /v1/backup` | `200` with a zip of the home folder, streamed as `application/zip` under a name such as `enkidu-backup-20261216-093005.zip`. See [Backup and restore](#backup-and-restore) |
| `POST /v1/conversations` | `201` with a new conversation. The body is optional: `{"spaceId": "<uuid>", "workingDirectory": "<full path>", "agentId": "<uuid>"}`. `agentId` is an id from `GET /v1/agents` and `spaceId` one from `GET /v1/spaces`, else `400`; the lead agent's id records no agent. In a space, a missing `workingDirectory` is the space's `working_folder`, else its files folder (made when needed), and a missing `agentId` is its lead. A space's agent needs that space's `spaceId` |
| `GET /v1/spaces` | `200` with the [spaces](#spaces), and what cannot be used or followed with the reason |
| `GET /v1/spaces/{name}`, `GET /v1/agents/{name}` | `200` with what the file of one space or agent says, its instructions included, in the fields that `PATCH` takes. An agent of a space is named `space:name`. `404` when there is none |
| `GET /v1/agents` | `200` with the [agents](#agents), the lead agent first, and the folders left out or partly ignored with the reason. Query: `spaceId` |
| `POST /v1/spaces`, `POST /v1/agents` | `201` when the space or agent was created. See [Changing spaces and agents](#changing-spaces-and-agents) |
| `PATCH /v1/spaces/{name}`, `PATCH /v1/agents/{name}` | `200` when it was changed or renamed |
| `DELETE /v1/spaces/{name}`, `DELETE /v1/agents/{name}` | `200` when its folder was moved into `removed/` |
| `GET /v1/settings/models` | `200` with `defaultModel`, `cheapModel`, `imageModel`, `speechModel`, `tidiesSpeech`, `reasoning` (`off`, `default` or `null`) and `builtInModel` |
| `PATCH /v1/settings/models` | `200` with them as they are after the change, which applies at once and is written to `config.yaml`. Body: any of `defaultModel`, `cheapModel`, `imageModel`, `speechModel`, `tidiesSpeech` and `reasoning`; a field left out is not changed, and `""` takes the setting out of the file. `400` for a model that cannot be used |
| `GET /v1/settings` | `200` with `dailyCapUsd` (`null` for no limit), `chatFolder` (`null` when none is set), `standardChatFolder`, `port` and `claudePath` |
| `PUT /v1/settings/daily-cap` | `200` with the settings, after the [daily limit](#spending-limits-on-runs) is set or, with `null`, taken away. Body: `{"usd": 5}`. It applies at once and is written to `config.yaml`. `400` for a limit of 0 or less |
| `PUT /v1/settings/chat-folder` | `200` with the settings, after the folder of chats that name none is set or, with `null` or `""`, taken out. Body: `{"path": "/home/you/projects"}`. It applies to chats made from then on. `400` for a path that is not full or is no folder |
| `GET /v1/permissions` | `200` with every tool as `items`, each with `tool`, the file's own `rule` (`allow`, `ask`, `deny`, or `null` where a space's or agent's file says nothing) and the rule `everywhere`. Without a query the file is `policies/default.yaml`; `space`, or `agent` with the `space` it is in, names the [`policy.yaml` beside it](#rules-for-a-space-or-an-agent). `404` for a space or agent that is not there, `400` when a file cannot be read |
| `PUT /v1/permissions` | `200` with the rules after one is changed, which the next tool call follows. Takes the same query. Body: `{"tool": "web_fetch", "rule": "allow"}`, or `null` as the rule to take the line out. Only that line of the file is written. `400` for a tool that is not listed, a rule that is no rule, or a file written so that a line cannot be changed |
| `GET /v1/memory` | `200` with the memory files as `items`, each with `target` (`user`, `instructions`, `learning`, `space` or `agent`), `space`, `agent` and how many `characters` it holds |
| `GET /v1/memory/file?target=...&space=...&agent=...` | `200` with the file's `text` and the `limit` of characters it may hold. `space` and `agent` name it as in the list. `404` for a file that is not listed |
| `PUT /v1/memory/file?target=...&space=...&agent=...` | `200` with the `text` and `limit` after saving. Body: `{"text": "...", "was": "..."}`, where `was` is the text that was read. `409` with `memory_changed` when the file no longer holds it, `400` for more than the limit. Saving is a [change](#changes-in-the-api) that can be undone |
| `GET /v1/models` | `200` with the models a chat can use and the default one. Query: `query` (words that must all be in the id or the name) and `limit` (1 to 1000). `502` when the list cannot be fetched and none is kept |
| `GET /v1/image-models` | `200` with `items`, each `id`, `name` and `price` (in words, left out when not known) of a model that makes pictures, and `default`, the one used when a message chooses none. `items` is empty while OpenRouter has no key. `502` when the list cannot be had |
| `GET /v1/speech-models` | `200` with `items` and `default` as above, of the models that write out speech. `502` when the list cannot be had |
| `POST /v1/speech` | `200` with `text`, what was said in the recording sent as the body, empty when nothing was heard. Its `Content-Type` is `audio/webm`, `mp4`, `ogg`, `mpeg`, `wav`, `aac` or `flac`; query `conversationId`, the chat it is said in, if there is one. `400` for another type, an empty recording or when OpenRouter has no key, `404` for no such chat, `413` for more than 20 MB, `502` when it cannot be written out |
| `POST /v1/conversations/{id}/compact` | `200` with `compacted` (false when there was nothing to summarize), `turns`, `tokensBefore` and `tokensAfter`. `409` while a reply is waiting or being written, `502` when the summary could not be made |
| `GET /v1/usage` | `200` with what the calls to models cost, added up. Query: `by` (`day`, the default, `agent`, `model`, `chat` or `purpose`), `from` and `to` (days written `yyyy-MM-dd`, in Enkidu's time zone, both included; the last 30 days by default). See [Usage](#usage-in-the-api) |
| `GET /v1/skills` | `200` with the skills, and the folders left out with the reason. Query: `spaceId` |
| `GET /v1/mcp` | `200` with the [MCP servers](#mcp-servers), how each is reached and whether it is running, and the entries left out with the reason. Lists without starting any. Query: `spaceId` |
| `GET /v1/mcp/{name}` | `200` with the server's `entry` as `mcp.yaml` writes it and the `secrets` it names, each with whether it is `set`, and for a server that can be [signed in to](#signing-in-to-a-server) its `signIn`: `none`, `connected` or `ended`. `space` names the space of one that is a space's. `404` when the file has none of the name |
| `PUT /v1/mcp/{name}` | `200` with the same after the entry is written. Body: `{"entry": {...}, "secrets": {"NAME": "value"}, "create": true}`. The values go to `secrets.env`, only for names the entry uses, and are never sent back. Only that server's lines of `mcp.yaml` are rewritten. `400` for an entry that cannot be used or a file that cannot be changed line by line, `409` with `create` when the name is taken |
| `DELETE /v1/mcp/{name}` | `204` after the entry is taken out and a running copy of the server is ended. Secrets stay in `secrets.env` |
| `POST /v1/mcp/{name}/try` | `200` after connecting once and disconnecting, with the `tools` it has, or an `error` that says why it could not. It starts the server's program |
| `POST /v1/mcp/{name}/sign-in` | `200` with the `url` of the service's page to [sign in](#signing-in-to-a-server) on. `404` for a program, or a server given an `Authorization` header. `400` when the web app is not set up, the server asks for no sign-in or it cannot be reached |
| `DELETE /v1/mcp/{name}/sign-in` | `204` after the sign-in is forgotten and a running copy of the server is ended |
| `GET /v1/accounts` | `200` with the servers signed in to: `name`, `space`, `address` (the host) and `state`, `connected` or `ended`. No token is ever returned |
| `GET /v1/accounts/google` | `200` with the Google account: `state` (`none`, `connected` or `ended`), `who`, `clientId`, `returnAddress` and `services`, each with `id` (`gmail`, `drive`, `calendar`), `title`, `on`, `granted` and `used`. No secret is ever returned |
| `POST /v1/accounts/google/sign-in` | Body `{"clientId":..., "clientSecret":..., "services":[...]}`, where the client is left out to use the stored one. `200` with the `url` of Google's page |
| `PUT /v1/accounts/google/services` | Body `{"services":[...]}`: the parts agents may use. `400` for one the sign-in has no rights for |
| `DELETE /v1/accounts/google` | `204` after the sign-in is forgotten and Google is told to end it |
| `GET /v1/accounts/microsoft` | `200` with the Microsoft account: `state`, `who`, `clientId`, `waiting` (the `code`, `url` and `until` of a sign-in under way), `failed` (why the last one did not complete) and `services` (`mail`, `calendar`, `files`) |
| `POST /v1/accounts/microsoft/sign-in` | Body `{"clientId":..., "services":[...]}`, where the client is left out to use the stored one. `200` with `code`, `url` and `until`; the service then waits for the code to be typed |
| `PUT /v1/accounts/microsoft/services` | Body `{"services":[...]}`: the parts agents may use. `400` for one the sign-in has no rights for |
| `DELETE /v1/accounts/microsoft` | `204` after the sign-in, or the code that waits, is forgotten |
| `GET /v1/tools` | `200` with the [custom tools](#custom-tools) and whether each is trusted, and the folders left out with the reason. Query: `spaceId` |
| `GET /v1/tools/{name}` | `200` with what the tool's folder holds: its `form` as `TOOL.md` says, the `problem` when it cannot be used, `trust`, the `secrets` it names with whether each is `set`, its `files` with their text, the folder's `fingerprint`, and `draft`, the folder of an update that is ready for it. `space` names the space of one that is a space's |
| `PUT /v1/tools/{name}` | `200` with the same after `TOOL.md`, and a script when one is given, are written. Body: `{"form": {"description": "...", "command": ["python3", "run.py"], "parameters": {"type": "object"}, "secrets": [], "timeoutSeconds": 60, "network": false}, "scriptFile": "run.py", "scriptText": "...", "secrets": {}, "create": true}`. The notes under the front matter of `TOOL.md` are kept. `400` for a tool that could not be used, `409` with `create` when the name is taken |
| `DELETE /v1/tools/{name}` | `204` after the tool's folder is removed. Secrets stay in `secrets.env` |
| `GET /v1/tool-drafts` | `200` with the folders that hold a `TOOL.md` among the agents' files, the chat folder and the folders of spaces, except those that update an installed tool |
| `DELETE /v1/tool-drafts` | `204` after one of them is moved to [Removed](#web-app). Query: `folder`, as listed. `404` for any other folder, `400` for a folder that is, or holds, one Enkidu works in |
| `GET /v1/tool-drafts/files` | `200` with what one of them holds, as for a tool. Query: `folder`, as listed. For a folder that updates a tool it also has `update`: the tool's `space`, `replaces` (the installed folder's fingerprint), `files` with their `diff`, `wider` (what it may reach that the tool cannot), `why` and `approves`. `404` for any other folder |
| `POST /v1/tool-drafts/install` | `200` with the tool after a copy of the folder is put in place. Body: `{"folder": "...", "fingerprint": "...", "space": null, "secrets": {}, "replace": false}`, with `replaces` for an update, which is what lets it count as your approval. `400` when the folder cannot be a tool or holds what cannot be shown (at most 20 text files of 100 KB each), `409` when it changed since it was shown (`draft_changed`) or a tool has its name and `replace` is not set |
| `GET /v1/conversations` | `200` with the saved chats, most recently active first. Query: `archived` (`exclude`, the default, `only` or `all`), `query` (words to search for), `limit` (1 to 1000, 50 by default), `spaceId` (only the chats of that space), `subagents` (`true` to include the chats of [sub-agents](#sub-agents)) and `before`. `next` is `null` when there are no more, and else is given as `before` to read on |
| `GET /v1/conversations/{id}` | `200` with the chat, everything said in it and where its events end. With `turns` (1 to 1000), only what was said in the newest of so many turns, and `earlier` says whether some were left out; `before` (a `turnId`) reads the turns ahead of that one, without `context` |
| `PATCH /v1/conversations/{id}` | `200` with the chat after the change. The body is `{"title": "...", "archived": true, "model": "provider:model", "reasoning": "high"}`, with any of them |
| `DELETE /v1/conversations/{id}` | `204`. `409` while a reply to the chat is being written |
| `GET /v1/conversations/{id}/export` | The chat as Markdown, `text/markdown` |
| `POST /v1/conversations/{id}/messages` | `202` with the message and turn ids. The body is `{"content": "...", "images": [{"mediaType": "image/png", "data": "<base64>"}]}`; `images` is optional, and `content` may be empty when there is an image and may have at most 200,000 characters. `imageModel`, one of `GET /v1/image-models`, asks for a [picture](#making-pictures) to be made with that model for this message. See [Images](#images-in-the-api) |
| `POST /v1/conversations/{id}/files?name=<name>` | `200` with `note`, the line that says in a message where the file is, after saving the request's body as a file of that name in `received/` of the chat's working folder, beside any of the same name. `413` over 20 MB or without a `Content-Length`, `400` for a chat with no working folder |
| `GET /v1/sent/{id}` | The copy of a file that [`send_file`](#approvals) sent to the web app, as a download. Its result names it in a line `[file: <id>, <size> bytes, <name>]`. `404` when there is none |
| `GET /v1/conversations/{id}/images/{imageId}` | `200` with the picture as it was sent. `404` with `image_not_found` for a picture not in that chat |
| `GET /v1/conversations/{id}/events` | The conversation as a stream of server-sent events |
| `POST /v1/conversations/{id}/turns/{turnId}/cancel` | `202`, and the turn ends as `interrupted`. A turn already over is left as it is |
| `POST /v1/conversations/{id}/approvals/{approvalId}` | `204` when the answer is taken. The body is `{"answer": "yes"}`, `"no"` or `"yes_for_chat"` for a call, and `{"answer": "reply", "text": "Friday"}` (up to 8000 characters) or `{"answer": "no"}` for a question; the other kind of answer is a `400`. The first answer wins. A question from handed work can be answered on the chat that asked for the work |

### Conversations

Each message you send starts a turn, in which the model replies, calling tools as it needs to. `workingDirectory` is a folder on the service's computer that relative paths start in. A message sent while a reply is running is accepted and answered afterwards, in the order sent. Replies carry on whether or not any client is connected. A turn that cannot be started ends as `failed` without a `turn.started`, and while the service cannot store how a turn ended, it keeps trying.

PowerShell, with `$token` set as above:

```powershell
$headers = @{ Authorization = "Bearer $token" }
$url = "http://127.0.0.1:47318/v1/conversations"
$id = (Invoke-RestMethod -Method Post -Uri $url -Headers $headers -ContentType application/json -Body '{}').id
Invoke-RestMethod -Method Post -Uri "$url/$id/messages" -Headers $headers -ContentType application/json -Body '{"content":"Hello, Enkidu"}'
curl.exe -N -H "Authorization: Bearer $token" "$url/$id/events"
```

Linux shell, with `token` set as above:

```bash
url=http://127.0.0.1:47318/v1/conversations
id=$(curl -s -X POST -H "Authorization: Bearer $token" $url | grep -o '"id":"[^"]*"' | cut -d'"' -f4)
curl -H "Authorization: Bearer $token" -H 'Content-Type: application/json' -d '{"content":"Hello, Enkidu"}' $url/$id/messages
curl -N -H "Authorization: Bearer $token" $url/$id/events
```

Creating a conversation returns:

```json
{"id":"01a246a9-c0ba-7dec-be53-69de78afbafa","spaceId":null,"createdAt":"2026-12-05T14:44:19.7700444+00:00","workingDirectory":null,"agentId":null}
```

Sending a message returns:

```json
{"messageId":"01a2463f-a03f-783e-bd00-935cb14a2fae","turnId":"01a2463f-a03f-7202-ac6c-50b752c8eb7e"}
```

### Saved chats

A chat is listed once it holds a message. `GET /v1/conversations?query=pumpkin` searches what was said and the titles; each result then carries a `snippet`, the best matching passage, which is `null` in a plain list. A query needs at least one word with a letter or digit in it, or the answer is `400`. The title of a chat is `null` until one is made, and `preview` is the start of what you first said. Renaming, archiving and choosing a model leave `updatedAt` as it was. `model` and `reasoning` are `null` while a chat uses the defaults. `kind` is `chat`, `handoff` for a chat that holds [work handed on](#handing-work-over), or `subagent` for a [sub-agent's](#sub-agents), and `parentId` is then the chat that asked for it. Here the second was handed its work by the first:

```json
{"items":[{"id":"01a25625-2a67-75d2-a575-f628b9477d43","title":"Invoice 42 drafted never sent","preview":"What happened to invoice 42 in billing?","createdAt":"2026-12-08T14:53:25.9916789+00:00","updatedAt":"2026-12-08T14:53:51.4974976+00:00","archivedAt":null,"workingDirectory":"C:\\work","model":null,"snippet":null,"reasoning":null,"agentId":null,"spaceId":null,"kind":"chat","parentId":null},{"id":"01a25625-7eff-7fc8-ab1f-e750d9b1fcd0","title":"Please record this note about the user: the user deploys on Fridays","preview":"Please record this note about the user: the user deploys on Fridays.","createdAt":"2026-12-08T14:53:47.6471258+00:00","updatedAt":"2026-12-08T14:53:50.5115132+00:00","archivedAt":null,"workingDirectory":"C:\\work","model":null,"snippet":null,"reasoning":null,"agentId":"01a25625-2b26-7083-8e46-2a32073f1a9a","spaceId":null,"kind":"handoff","parentId":"01a25625-2a67-75d2-a575-f628b9477d43"}]}
```

`PATCH` takes a `title` of 1 to 200 characters on one line, and `archived`, which `true` sets and `false` clears. Reading one chat returns `summary`, `messages` in the order the model is given them (a message sent while a reply was running comes after that reply), and `lastEventSeq`, the number of the last event, which a client follows the stream after. `context` says how much of the model's window the finished turns take: `tokens` is an estimate from the length of the text (at about 3.5 characters to a token, leaving out the instructions and tool descriptions that go with every request) and `window` is the most the model takes in one request. It is only given when one chat is read, and the example below leaves it out. `active` is `null` when no reply is being written. Otherwise it holds the `turnId` and `followAfter`: follow the stream after that number to see the reply as it arrives and any approval it asks for, after showing the stored messages of the other turns.

```json
{"summary":{"id":"01a249f4-9ada-714f-9192-4646ba7a069e","title":"Soup plans","preview":"Give me a one-line recipe idea for pumpkin soup.","createdAt":"2026-12-06T06:04:56.9227145+00:00","updatedAt":"2026-12-06T06:04:58.9372236+00:00","archivedAt":"2026-12-06T06:05:07.0976892+00:00","workingDirectory":"C:/work/soup","model":null,"snippet":null,"reasoning":null,"agentId":null,"spaceId":null,"kind":"chat","parentId":null},"messages":[{"id":"01a249f4-9b39-7395-91e0-9bf5fa6e1379","turnId":"01a249f4-9b39-7d14-9484-721ca3f9a7de","role":"user","content":"Give me a one-line recipe idea for pumpkin soup.","createdAt":"2026-12-06T06:04:57.0161274+00:00","toolCalls":null,"tool":null,"failed":false},{"id":"01a249f4-9b85-799a-800d-56f6905652ca","turnId":"01a249f4-9b39-7d14-9484-721ca3f9a7de","role":"assistant","content":"Roast the pumpkin with onion and garlic, simmer in stock with a pinch of nutmeg and a splash of cream, then blend smooth.","createdAt":"2026-12-06T06:04:58.9372236+00:00","toolCalls":null,"tool":null,"failed":false}],"lastEventSeq":23,"active":null}
```

### Models

`GET /v1/models` lists each model with its provider, context length, prices in US dollars per million tokens, what it allows of reasoning, and whether its provider can be used now. Prices and context length are `null` when the provider does not say. An empty `levels` means the provider does not say which levels the model accepts. `acceptsImages` is true when the provider lists images among the model's inputs.

### Images in the API

A message may carry up to 8 pictures of PNG, JPEG, GIF or WebP, up to 5 MB each before base64, and the whole request is limited to 64 MiB. `mediaType` must be the type the bytes really are, as their first bytes show. The picture is refused with `400 invalid_request`, and nothing is stored, when `data` is not base64 or is empty, when the file is of another kind or larger than the limit, when `mediaType` says another type than the file is, when there are more than 8, or when the chat's model does not take images (`GET /v1/models` shows which do). If the list of models cannot be had, the pictures are sent on.

The message in `GET /v1/conversations/{id}` and in the `message.created` event then has `images` (a tool message and `tool.completed` have them too, for pictures a tool returned), each with `id`, `mediaType` and `bytes` (the size). The picture itself is at `GET /v1/conversations/{id}/images/{imageId}`, with its own type as `Content-Type`.

```json
{"items":[{"id":"openrouter:deepseek/deepseek-v4.1-flash","provider":"openrouter","name":"DeepSeek: DeepSeek V4.1 Flash","contextLength":1048576,"promptPrice":0.0503000000,"completionPrice":0.48000000,"reasoning":{"mandatory":false,"levels":["off","low","high","max"],"defaultLevel":"high"},"available":true,"acceptsImages":true}],"defaultModel":"openrouter:deepseek/deepseek-v4.1-flash"}
```

`PATCH /v1/conversations/{id}` with a `model` and a `reasoning` level sets them for the chat's next turn. An empty string goes back to the default, and `null` or leaving it out keeps what is set, except that a new `model` clears the level unless one comes with it. The choice is checked against the list: a model that is not listed or cannot call tools, or a level the model does not allow, is refused with `400` and a message saying why. When the list cannot be fetched at all, a well formed choice is accepted as sent.

```json
{"id":"01a24a17-55fe-7d54-bc8b-79b948cd802d","title":null,"preview":null,"createdAt":"2026-12-06T06:42:53.0547999+00:00","updatedAt":"2026-12-06T06:42:53.0547999+00:00","archivedAt":null,"workingDirectory":null,"model":"openrouter:deepseek/deepseek-v4.1-flash","snippet":null,"reasoning":"high","agentId":null}
```

### Provider keys in the API

`GET /v1/extensions` lists the [extensions](#extensions): `folder`, where one goes, and `items`, each with `name`, `version` (the Enkidu version it was built for, or `null`), `problem` (why it is not loaded, or `null`) and `lines`, each a `label` and a `value`.

`GET /v1/providers` lists the providers: `name`, `keyName` (what the key is called in `secrets.env` and in the environment; `null` for one that needs none), `keySource`, which is `file`, `environment` or `null` when no key is set, and `untried`, which is `true` for the providers that Enkidu has been tried against only through a stand-in. `PUT /v1/providers/{name}/key` with `{"key": "..."}` stores a key, replacing the one in `secrets.env`, and `DELETE` removes it; both answer with the provider as `GET` lists it. A key is never returned. A key that comes from the environment cannot be replaced or removed, which is a `409` with the code `key_from_environment`; a key that is not one (see [Provider keys](#provider-keys)), and a key for a provider that needs none, are a `400`; an unknown provider, and removing a key that is not stored, are a `404`.

```json
{"items":[{"name":"openrouter","keyName":"OPENROUTER_API_KEY","keySource":null,"untried":false},{"name":"openai","keyName":"OPENAI_API_KEY","keySource":"file","untried":true},{"name":"gemini","keyName":"GEMINI_API_KEY","keySource":null,"untried":true},{"name":"mistral","keyName":"MISTRAL_API_KEY","keySource":null,"untried":true},{"name":"groq","keyName":"GROQ_API_KEY","keySource":null,"untried":true},{"name":"xai","keyName":"XAI_API_KEY","keySource":null,"untried":true},{"name":"deepseek","keyName":"DEEPSEEK_API_KEY","keySource":null,"untried":true},{"name":"ollama","keyName":null,"keySource":null,"untried":true}]}
```

### Password vault in the API

`GET /v1/vault` lists the entries of the [vault](#password-vault): `name`, `site` and `username`. A password is never returned. `PUT /v1/vault/{name}` with `{"site": "https://github.com", "username": "alice", "password": "..."}` stores an entry, replacing any of the name, and answers with it as `GET` lists it; an entry that will not do is a `400`. `DELETE /v1/vault/{name}` removes it and answers `204`, or `404` when there is none.

### Skills

`GET /v1/skills` reads the skills folder as it is now. `items` holds the usable skills, by name, and `problems` the folders that were left out and why. A folder without a `SKILL.md` is not a skill and is not reported. With `spaceId` the skills are those of a chat in that space, and `space` names the space a skill belongs to. Without it only the skills that work everywhere are listed.

```json
{"items":[{"name":"code-word","description":"Tells the secret code word. Use when asked for the code word.","space":null}],"problems":[{"folder":"broken","reason":"SKILL.md must start with a --- block holding name and description."}]}
```

### Knowledge

`GET /v1/knowledge` reads the knowledge folders as they are now. `items` holds the usable documents by path, and `problems` the files and folders that were left out and why, a space's with `space:` before the path. `size` counts characters, `updated` is empty when the file gives no day, and `oversized` is true over 4000 characters. With `spaceId` the documents are those of a chat in that space, which take the place of one at the same path, and `space` names the space a document belongs to. `GET /v1/knowledge/{path}` returns one document with its text, and is a 404 when there is none. A `spaceId` that is not a space is a 400.

```json
{"items":[{"path":"career/cv","description":"Work history, roles and dates.","updated":"2026-12-01","size":53,"oversized":false,"space":null}],"problems":[{"path":"health/diet","reason":"The file must start with a --- block holding a description."}]}
```

```json
{"info":{"path":"career/cv","description":"Work history, roles and dates.","updated":"2026-12-01","size":53,"oversized":false,"space":null},"text":"Ten years of backend work.\nLast role: staff engineer."}
```

`POST /v1/knowledge/{path}` writes a new document from `{"description":"...","text":"..."}` and answers 201. `PATCH` changes one from `{"description":"..."}`, `{"text":"..."}` or both, or moves it from `{"to":"new/path"}`, which is given alone. `DELETE` retires it. Each takes `spaceId` to work on a space's knowledge, and answers with what was done. The rules are those of [Writing documents](#writing-documents): a path that is not valid, a missing description or text, text that is too long and a move combined with another change are a 400, a missing document is a 404, and a document that is already there is a 409.

`POST /v1/knowledge-librarian` makes the task of [Tidying the knowledge](#tidying-the-knowledge), for the space of `spaceId` or for the knowledge that works everywhere. It is held, answers 201 with what was done, and is a 409 when the task is already there.

```json
{"message":"Added the document visa to the knowledge that works everywhere. It holds 19 of the 4000 characters it may."}
```

```json
{"message":"Retired the document immigration/visa of the knowledge that works everywhere. It is now knowledge/removed/immigration/visa-20261214-193723.md."}
```

### Changes in the API

`GET /v1/changes` lists the [recorded changes](#undoing-a-change), newest first. `kind` (`memory`, `knowledge`, `skill`, `agent` or `space`), `spaceId` and `limit` (1 to 500, default 50) narrow it; anything else for those is a 400. `next` is given as `before` to read on, and is `null` when there are no more. An item holds `id`, `kind`, `summary`, `createdAt`, the space it belongs to (`spaceId`, `space`), the chat that made it (`conversationId`, `conversationTitle`, `agentId`; all null for a change made by a command, and `conversationId` and its title null once the chat is deleted), `undoesId` for a change that took another back, and `undoneAt` while it has been taken back.

```json
{"items":[{"id":"01a28d50-f360-754b-adfb-bf6523dfb78e","kind":"knowledge","summary":"Added the document career/cv to the knowledge that works everywhere","createdAt":"2026-12-19T08:00:22.3685643+00:00","spaceId":null,"space":null,"conversationId":"01a28d50-c355-79a4-88cb-4f925aec020d","conversationTitle":"Save user preference for tea","agentId":null,"undoesId":null,"undoneAt":"2026-12-19T08:01:06.8358985+00:00"}],"next":null}
```

`GET /v1/changes/{id}` returns `{"change":{...},"diff":"..."}`, where `diff` lists what the change moved and the files it wrote as lines removed and added, and is a 404 when there is no such change.

```json
{"change":{"id":"01a28d50-f360-754b-adfb-bf6523dfb78e","kind":"knowledge","summary":"Added the document career/cv to the knowledge that works everywhere","createdAt":"2026-12-19T08:00:22.3685643+00:00",...},"diff":"knowledge/career/cv.md:\n@@ new file @@\n+ ---\n+ description: Work history.\n+ updated: 2026-12-19\n+ ---\n+ \n+ Ten years of backend work."}
```

`POST /v1/changes/{id}/undo` takes it back and answers with what was done, as `{"message":"..."}`. It is a 404 when there is no such change and a 409 with the code `undo_refused` when it cannot be taken back, with the reason in `detail`.

### Files in the API

`GET /v1/files` lists the [files](#the-list-of-files), newest change first, after looking at the files folders. Query: `spaceId`, `taskId`, `runId`, `conversationId`, `sentTo` (a chat, for the files the user sent to it), `noSpace` (`true` for those in no space), `byTask` (`true` for those a task made) and `state` (`present`, `missing` or `removed`; without it, the files that are present or missing). A `state` that is none of the three is a 400. With `limit` (1 to 200) it answers a page at a time: `total` says how many there are, with the first page, and `next` is given as `before` to read on, and is `null` when there are no more.

```json
{"items":[{"id":"01a27543-e474-7fe4-a75f-03e0bc20fe6e","path":"files/removed/page-20261214-155524.html","name":"page-20261214-155524.html","description":null,"mediaType":"text/html","sizeBytes":10,"sha256":"ad60668963d8dc89c3214a05722e59d7bbd6873ea17a2434c17434ebaf45971a","state":"removed","createdAt":"2026-12-14T15:55:13.3907399+00:00","updatedAt":"2026-12-14T15:55:24.6032114+00:00","spaceId":null,"space":null,"conversationId":null,"conversationTitle":null,"runId":null,"taskId":null,"task":null,"agentId":null,"fullPath":"/home/you/.enkidu/files/removed/page-20261214-155524.html"}],"next":null,"total":null}
```

`path` is relative to the home folder, and `fullPath` is where the file is on this computer. `conversationId`, `runId`, `taskId` and `agentId` say who made the file or changed it last, and are `null` for a file put there by hand; `agentId` is also `null` for the lead agent. `GET /v1/files/{id}` returns one file, and is a 404 when there is none. `GET /v1/files/{id}/content` returns what is in it with its `mediaType` as `Content-Type`, as a download, under a `Content-Security-Policy` that keeps a page or script in it from running; a file that is missing or removed is a 404.

`PATCH /v1/files/{id}` changes a file from `{"name":"q4.md"}` (renames it where it is), `{"path":"old/q4.md"}` (moves it, to a path inside the files folder it is in) or `{"description":"The Q4 report"}` (an empty text takes the description away), and answers with the file. A name or path that is not valid or leaves the files folder is a 400, and a path that is taken is a 409. `DELETE /v1/files/{id}` moves the file into `removed/` and answers with the file, now `removed` and at its new path; a file that was removed already is a 400.

A run in `GET /v1/tasks/{name}/runs` has `files`, the paths of what the run made, and it is empty for a run that made none.

### Removed

`GET /v1/removed` lists what was moved aside (files, tasks, tools, agents, spaces, skills and knowledge documents), newest first. An item holds `path` (where it is now), `kind` (`file`, `task`, `tool`, `agent`, `skill`, `space`, `knowledge` or `other`), `name`, `removedAt`, `sizeBytes`, `space`, `canRestore`, `taken` (something else stands where it was) and `guessed` (where it goes back to was read from its name, as nothing recorded it).

```json
{"items":[{"path":"removed/20270101-101500-task-nightly.md","kind":"task","name":"nightly","removedAt":"2027-01-01T10:15:00+00:00","sizeBytes":71,"space":null,"canRestore":true,"taken":false,"guessed":false}]}
```

`GET /v1/removed/preview?path=<path>` returns `{"text":"..."}`, the start of what it holds, or `null` for what is not text. `POST /v1/removed/restore` with `{"path":"<path>"}` puts it back where it was and answers with `{"message":"..."}`: a task comes back on hold and a custom tool asks again at its next use. It is a 409 when something stands there now. `DELETE /v1/removed?path=<path>` deletes one for good, and `POST /v1/removed/delete` with `{"paths":["<path>"]}` deletes several: only those named, so what was moved aside since you read the list stays. Only a path the list holds is taken; anything else is a 404.

### Custom tools

`GET /v1/tools` reads the tools folders as they are now. `items` holds the usable tools, by name, and `problems` the folders that were left out and why. `trust` is `trusted` for a tool as it was when you trusted it, `new` for one you have not been asked about, and `changed` for one whose folder is not as it was then. The next call of a tool that is not `trusted` asks first. With `spaceId` the tools are those given to a chat in that space, and `space` names the space a tool belongs to. Without it every tool there is is listed, those of each space included. `update` is the folder of an update Enkidu wrote for the tool, or `null`.

```json
{"items":[{"name":"lookup-invoice","description":"Finds an invoice by its number and returns its status and amount.","space":null,"trust":"trusted","secrets":["INVOICE_API_KEY"],"update":null}],"problems":[]}
```

### MCP servers

`GET /v1/mcp` reads the `mcp.yaml` files as they are now. `items` holds the usable servers and `problems` the entries that were left out and why. `kind` is `local` for a program Enkidu starts and `remote` for a server at an address. `state` is `not started`, `running` or `failed`; `tools` is how many tools a running server has, and `error` says why a server failed. With `spaceId` the servers are those given to a chat in that space, and `space` names the space a server belongs to. Without it every server there is is listed, those of each space included.

```json
{"items":[{"name":"files","description":"Reads and lists files in the work folder","space":null,"kind":"local","state":"running","tools":16,"error":null}],"problems":[]}
```

### Agents

`GET /v1/agents` reads the agents folders as they are now. `items` holds the usable agents, the lead agent first, and `problems` the folders that were left out and why, or an agent's `tools`, `delegates_to` or `delegates_to_spaces` entry that names nothing there is. `orchestrator` is true for the lead agent. A `null` model, reasoning or tools means the agent does not set it. A chat names its agent with `agentId` when it is created, and keeps it. Without `spaceId` every agent is listed, and a space's agent is named `space:name`. With it, the agents are those of a chat in that space, by their own names.

```json
{"items":[{"id":"01a25122-08d6-7778-be69-d45ed63e6e91","name":"enkidu","description":"The lead agent, used when a chat names no other agent.","model":null,"reasoning":null,"tools":null,"orchestrator":true,"space":null},{"id":"01a25122-0d8a-7a89-bdda-a33d162adbb5","name":"researcher","description":"Test agent that shouts a code word and has only read_file.","model":null,"reasoning":null,"tools":["read_file"],"orchestrator":false,"space":null},{"id":"01a25122-0d91-745c-9351-848117021987","name":"work:reviewer","description":"Reviews changes.","model":null,"reasoning":null,"tools":null,"orchestrator":false,"space":"work"}],"problems":[]}
```

### Spaces

`GET /v1/spaces` reads the spaces folder as it is now. `items` holds the usable spaces by name, and `problems` the folders that were left out and why, or a `lead` or `working_folder` of a listed space that cannot be followed. A `null` lead or working directory means the space sets none. `sandbox` and `sandboxNetwork` are what its `SPACE.md` says about the [sandbox](#sandbox), `null` when it leaves them to `config.yaml`. A chat names its space with `spaceId` when it is created, and stays in it; `GET /v1/conversations` and `GET /v1/conversations/{id}` return it.

```json
{"items":[{"id":"01a25122-0d72-7d8b-94fd-d71741e0fecf","name":"work","description":"The billing service and its on-call notes.","lead":"reviewer","workingDirectory":"C:\\code\\billing","sandbox":null,"sandboxNetwork":null}],"problems":[]}
```

### Changing spaces and agents

These do what the [commands](#creating-and-changing-spaces-and-agents) do. In an address, an agent of a space is `space:name`. A `POST` body needs `name` and `description`. `POST` and `PATCH` take any of `description`, `instructions`, `lead`, `workingFolder` (a full path), `model`, `reasoning`, `tools`, `delegatesTo` and `delegatesToSpaces`; a field left out is not changed. A `PATCH` can also have `unset`, a list of the settings to take out of the file, by their names there such as `working_folder`; or `name`, on its own, to rename. `DELETE` takes no body and does not ask.

The reply says what was done, and what that opens:

```json
{"message":"Changed the agent researcher, in agents/researcher/AGENT.md.\nIt has every tool, as far as your policy allows."}
```

### Tasks

`GET /v1/tasks` reads the task files as they are now. `items` holds the usable tasks by name, and `problems` the files that were left out and why, or a task that names an agent that does not exist. `status` is `held`, `released` or `done`, and a task the service has not heard of is held. `kind` is `recurring` when there is a `cron`, and otherwise `once`. `nextDue` is when the task is next wanted, `null` for a task with no time, a task that is done, or a one-off time that has passed. `missed` is true for a released task whose time had passed when it was released, which therefore does not run by itself. `lastRun` is the newest run, when there is one. `capUsd` is the task's limit on one run, `null` for none. `holdHours` is the task's own wait for an answer, `null` for the default, and `waitingApprovals` is how many questions from its runs are waiting. `runner` and `folder` are those of a task done by [Claude Code](#tasks-done-by-claude-code), and `null` for any other. `?spaceId=` lists the tasks as they are inside a space, by their own names.

```json
{"items":[{"id":"01a26aa5-902f-7ad6-b338-4ec685efa06c","name":"report","title":"Weekly status report","prompt":"Write it.","kind":"recurring","status":"held","agent":null,"space":null,"cron":"0 9 * * 1","at":null,"timeZone":"Europe/London","catchUp":"once","nextDue":"2026-12-14T09:00:00+00:00","lastRun":null,"holdHours":null,"waitingApprovals":0,"capUsd":null,"runner":null,"folder":null,"missed":false}],"problems":[]}
```

### Releasing and running tasks in the API

`POST /v1/tasks/{name}/release`, `/hold` and `/run` do what the [commands](#releasing-and-running-tasks) do, and `POST /v1/tasks/release-all` releases every held task (`?spaceId=` for the tasks seen inside a space). A name that is not there is a `404`. The reply says what was done, and lists the runs that were started or skipped:

```json
{"message":"Released the task again. It was started.","runs":["01a26ac3-c6cf-79b1-8d00-759df6e269da"]}
```

`GET /v1/tasks/{name}/runs` lists the task's runs, newest first. `limit` (1 to 200, 50 by default) says how many, and `next` is given as `before` to read on, and is `null` when there are no more. `status` is `queued`, `running`, `completed`, `failed`, `skipped` or `stopped`, `reason` says why a run failed, was skipped or was stopped, `conversationId` is its chat, `null` while it is queued and after the chat is deleted, and `costUsd` is what it spent, `null` when nothing is known to have been:

```json
{"items":[{"id":"01a26ea6-3f72-7c28-b250-007af39bdbda","status":"stopped","reason":"This run has spent $0.000446, which is its limit of $0.000001, so it was stopped.","conversationId":"01a26ea6-3fa6-749b-bca8-5d4976fbc9ca","dueAt":null,"createdAt":"2026-12-13T09:05:18.706417+00:00","startedAt":"2026-12-13T09:05:18.7945121+00:00","endedAt":"2026-12-13T09:05:21.5325201+00:00","costUsd":0.00044576}],"next":null}
```

### Questions waiting

`GET /v1/notices` is a stream of server-sent events about what happens anywhere in the service: one event per notice, named by its `type`, with the notice as its JSON data. It opens with `ready`, sent once listening has begun, then tells of `approval.requested` (the question, with `watched` for whether a client is following its chat and `canGrant` for whether answering for the whole chat applies), `approval.resolved` (`approvalId`, `kind` and `outcome`, `approved`, `denied` or `expired`; a question that was answered is `approved`, and one left unanswered is `denied`), `run.ended` (the task and the run), `chat.unwatched` (the last client left a chat that has a question open) and `account.ended` (`account`: a sign-in that no longer works, `Google`, `Microsoft` or a server's host). Notices are not stored and are not replayed: after a reconnect, list what is open with `GET /v1/approvals?pending` and `GET /v1/runs?endedAfter=<time>`, which lists the runs of every task that ended after the time, oldest first, each with its task's name.

`GET /v1/approvals?pending` lists the questions about calls that are waiting for an answer, in every chat, oldest first. `conversationId` is the chat to answer in, with the answer call in the [table above](#api): for work handed on, it is the chat you started, or the run's. `kind` says what sort of question it is: `approval` for a call, with `tool` and `summary` saying what it would do, and `question` for something an agent asks you, with `tool` `ask_user`, `summary` the question and `choices` the answers it offers: `options`, each with a `label` and a `detail` or `null`, and `several` for whether more than one can be chosen. An answer is sent as words all the same, with the labels chosen joined by a comma, or any others. `choices` is `null` for a question with no options and for a call. `expiresAt` is when the call is declined, and `task` is the task whose run asked; both are `null` for a chat of your own, which waits as long as it takes. `canGrant` says whether answering for the rest of the chat applies, and `watched` whether a client is following the chat now. Without `?pending` the call is refused with a `400`.

```json
{"items":[{"approvalId":"01a284b0-63e8-7961-b662-5ccafc3cbad3","conversationId":"01a284b0-6336-797a-8cda-1e7fd4869dfe","tool":"ask_user","summary":"Which day do we deploy?","askedAt":"2026-12-17T15:48:02.1552925+00:00","expiresAt":"2026-12-18T03:48:02.1552925+00:00","task":"plan","kind":"question","canGrant":false,"watched":false}]}
```

### Changing tasks

These do what the [commands](#tasks) do. In an address, a task of a space is `space:name`. A `POST` body needs `name`, `title` and `prompt`, and may have `released: true` to make the task released when it is made. `POST` and `PATCH` take any of `title`, `prompt`, `agent`, `cron`, `at`, `timezone`, `catchUp`, `holdHours`, `capUsd`, `runner` and `folder`; a field left out is not changed. A `PATCH` can also have `unset`, a list of the settings to take out of the file by their names there, such as `catch_up`; or `name`, on its own, to rename. `DELETE` takes no body and does not ask.

```json
{"message":"Created the task report, in tasks/report.md. It starts held: nothing runs until you release it."}
```

A task that would not be read back is refused with a `400` and the reason, a name that is taken with a `409`, and a task or space that is not there with a `404`:

```json
{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.1","title":"Bad Request","status":400,"detail":"The cron \"nonsense\" is not a five-field cron expression: minute, hour, day of month, month, day of week.","code":"invalid_request","traceId":"00-f38916a317587f7ef647dfb03a3c432a-194f966b22e9dea9-00"}
```

### Usage in the API

`GET /v1/usage` adds up the recorded calls of the days from `from` to `to`, in Enkidu's [time zone](#time-zone), in groups by one thing. `key` names the group: a day, an agent id (the lead agent's chats are listed under its own id), a model, a chat id or a purpose. What was spent outside a chat, as speech before a chat exists is, has an empty `key` by agent and by chat. `label` is the agent's name or the chat's title when there is one. `costUsd` adds up the calls that have a price and `unpricedCalls` counts those that have none; `costUsd` is `null` when none has one. The groups are in order of day, or of tokens spent.

```json
{"by":"purpose","from":"2026-11-07","to":"2026-12-06","groups":[{"key":"reply","label":null,"calls":8,"inputTokens":21612,"outputTokens":401,"cachedTokens":15232,"costUsd":0.0015542579,"unpricedCalls":0},{"key":"search","label":null,"calls":2,"inputTokens":2817,"outputTokens":32,"cachedTokens":0,"costUsd":0.014198522,"unpricedCalls":0},{"key":"title","label":null,"calls":2,"inputTokens":252,"outputTokens":14,"cachedTokens":0,"costUsd":5.7675E-05,"unpricedCalls":0}],"total":{"key":"total","label":null,"calls":12,"inputTokens":24681,"outputTokens":447,"cachedTokens":15232,"costUsd":0.0158104549,"unpricedCalls":0}}
```

### Event stream

The stream first replays what is stored and then follows the conversation live, until you disconnect or the service stops. This is the start of a stream, as it arrives while the reply is being written:

```
event: message.created
data: {"seq":1,"type":"message.created","conversationId":"01a2463f-9fd3-77c7-a9ec-ee5cb4239ae7","createdAt":"2026-12-05T12:48:24.6398923+00:00","data":{"messageId":"01a2463f-a03f-783e-bd00-935cb14a2fae","turnId":"01a2463f-a03f-7202-ac6c-50b752c8eb7e","role":"user","content":"Hello, Enkidu"}}
id: 1

event: turn.queued
data: {"seq":2,"type":"turn.queued","conversationId":"01a2463f-9fd3-77c7-a9ec-ee5cb4239ae7","createdAt":"2026-12-05T12:48:24.6398923+00:00","data":{"turnId":"01a2463f-a03f-7202-ac6c-50b752c8eb7e"}}
id: 2

event: turn.started
data: {"seq":3,"type":"turn.started","conversationId":"01a2463f-9fd3-77c7-a9ec-ee5cb4239ae7","createdAt":"2026-12-05T12:48:24.6417428+00:00","data":{"turnId":"01a2463f-a03f-7202-ac6c-50b752c8eb7e"}}
id: 3

event: message.delta
data: {"seq":4,"type":"message.delta","conversationId":"01a2463f-9fd3-77c7-a9ec-ee5cb4239ae7","createdAt":"2026-12-05T12:48:24.6464178+00:00","data":{"messageId":"01a2463f-a043-7899-a079-96b55c46aa70","turnId":"01a2463f-a03f-7202-ac6c-50b752c8eb7e","text":"Hello!"}}
id: 4
```

| Event | Meaning | `data` |
|---|---|---|
| `message.created` | You sent a message | `messageId`, `turnId`, `role`, `content`, and `images` when pictures were sent |
| `turn.queued` | A reply is waiting to run | `turnId` |
| `turn.started` | The reply is being written | `turnId` |
| `message.delta` | The next piece of the reply | `messageId`, `turnId`, `text` |
| `message.completed` | A finished reply, in full. A turn has one for each step; a step that only calls tools has no text | `messageId`, `turnId`, `role`, `content` |
| `tool.started` | A tool the model called is being dealt with | `turnId`, `callId`, `name`, `arguments` (JSON text as the model wrote it) |
| `approval.requested` | The call waits for your answer | `approvalId`, `turnId`, `callId`, `tool`, `summary` (what it would do; for a change or a command, several lines separated by `\n`), `agent` (the one that asks, in handed work; otherwise `null`), `handedTo` (on the chat that asked for the work, the chat the question comes from; otherwise `null`), `canGrant` (whether allowing the tool for the rest of the chat applies; `false` for a call asked about every time, where such an answer counts as a plain yes), `choices` (the answers a question offers, as in [Questions waiting](#questions-waiting); otherwise `null`) |
| `handoff.started` | A task was handed on, or a sub-agent started, and its chat can be followed | `turnId`, `callId`, `conversationId` (the linked chat), `agent`, `space` (`null` for none), `kind` (`handoff` or `subagent`; for a sub-agent, `agent` and `space` are the caller's) |
| `approval.resolved` | The wait is over | `approvalId`, `turnId`, `status`: `approved`, `denied` or `expired`; `forChat` |
| `tool.completed` | What the tool returned | `messageId`, `turnId`, `callId`, `name`, `failed`, `content`, and `images` when the tool returned pictures |
| `context.compacted` | Earlier turns were summarized | `turnId` (null when you asked for it), `turns`, `tokensBefore`, `tokensAfter`: estimates in tokens |
| `turn.completed` | The turn is over | `turnId`, `status`: `completed`, `failed` or `interrupted`; a failed turn may carry `error` |

A call and its result, from a turn that read a file:

```
event: tool.started
data: {"seq":9,"type":"tool.started","conversationId":"01a246a8-a7d0-7c88-b715-0c063113386c","createdAt":"2026-12-05T14:43:09.4215624+00:00","data":{"turnId":"01a246a8-a7ec-70ce-83b2-79240938c164","callId":"call_133f3b56dfd44ef99d6bf2072d982022","name":"read_file","arguments":"{\"path\": \"notes/current.txt\"}"}}
id: 9

event: tool.completed
data: {"seq":10,"type":"tool.completed","conversationId":"01a246a8-a7d0-7c88-b715-0c063113386c","createdAt":"2026-12-05T14:43:09.4253084+00:00","data":{"messageId":"01a246a8-aded-7216-b6ab-884057076003","turnId":"01a246a8-a7ec-70ce-83b2-79240938c164","callId":"call_133f3b56dfd44ef99d6bf2072d982022","name":"read_file","failed":false,"content":"owner: build team\r\ncodename: heron\r\nstatus: draft\r\n"}}
id: 10
```

A call that waited for approval, and the answer (the path is shortened here):

```
event: approval.requested
data: {"seq":8,"type":"approval.requested","conversationId":"01a246d3-6fa7-75b5-b6ee-524f3b640e18","createdAt":"2026-12-05T15:29:52.6145061+00:00","data":{"approvalId":"01a246d3-73e6-78b8-9018-1a2302d785c7","turnId":"01a246d3-6fc3-77bd-8b95-7acedec1e41d","callId":"chatcmpl-tool-b5dfe1391c1e9765","tool":"read_file","summary":"Read C:\Users\you\shared\budget.txt, outside the working folder","agent":null,"handedTo":null}}
id: 8

event: approval.resolved
data: {"seq":9,"type":"approval.resolved","conversationId":"01a246d3-6fa7-75b5-b6ee-524f3b640e18","createdAt":"2026-12-05T15:29:52.6382768+00:00","data":{"approvalId":"01a246d3-73e6-78b8-9018-1a2302d785c7","turnId":"01a246d3-6fc3-77bd-8b95-7acedec1e41d","status":"approved","forChat":false}}
id: 9
```

A question from handed work comes on the stream of the chat that asked for the work, as well as on the linked chat's own, with the turn of the stream it is on. Answer it on either. Here it follows the `handoff.started` that named the linked chat:

```
event: handoff.started
data: {"seq":77,"type":"handoff.started","conversationId":"01a25625-2a67-75d2-a575-f628b9477d43","createdAt":"2026-12-08T14:53:47.649276+00:00","data":{"turnId":"01a25625-79fa-7184-8ba2-4a387d3851bf","callId":"call_d763af008b7a48b18abe6472dd159cf2","conversationId":"01a25625-7eff-7fc8-ab1f-e750d9b1fcd0","agent":"writer","space":null,"kind":"handoff"}}
id: 77

event: approval.requested
data: {"seq":78,"type":"approval.requested","conversationId":"01a25625-2a67-75d2-a575-f628b9477d43","createdAt":"2026-12-08T14:53:49.0818795+00:00","data":{"approvalId":"01a25625-8499-77b7-a571-88c92cc87132","turnId":"01a25625-79fa-7184-8ba2-4a387d3851bf","callId":"call-1d13f324-2794-431d-957d-8d3d2c9ff4ee","tool":"memory","summary":"Add to what is known about the user, in USER.md:\n@@ line 2 @@\n  # About you\n+ - Deploys on Fridays.","agent":"writer","handedTo":"01a25625-7eff-7fc8-ab1f-e750d9b1fcd0"}}
id: 78
```

An event's `id` is its number within the conversation. To resume after a disconnect, send the last one you saw in the `Last-Event-ID` header, or as `?after=<number>`. The header wins when both are present.

Numbers always increase but can skip: once a reply is complete, its `message.delta` events are removed and `message.completed` stands for them. Treat its `content` as the reply, replacing whatever you assembled from the pieces. The pieces of a failed or interrupted reply are kept.

Cancelling a turn ends it as `interrupted`, whether it is running or still waiting. Stopping the service ends the running reply as `interrupted` and closes open streams. Messages still waiting are answered when the service next starts.

### Failed turns

The `error` of a failed turn has a `code` and a `message` written for the user, which can include the provider's own explanation. This is the end of a turn when there is no key (the path is shortened here):

```json
{"turnId":"01a2463f-bf21-76bc-9577-0e8b46350dc0","status":"failed","error":{"code":"missing_api_key","message":"There is no OpenRouter API key. Run \"enkidu providers add openrouter\" to store one in C:\\Users\\you\\AppData\\Roaming\\enkidu\\secrets.env, or set the environment variable OPENROUTER_API_KEY and restart the service."}}
```

| `code` | Cause |
|---|---|
| `missing_api_key` | The provider has no key set |
| `provider_auth` | The key was refused, or holds characters no key has; for a Claude model, the program is signed out |
| `provider_not_installed` | The `claude` program is not found, or cannot be started |
| `unknown_provider` | The model id names no known provider |
| `insufficient_credit` | The account or key is out of credit |
| `rate_limited` | Too many requests |
| `request_rejected` | The provider would not take the request, for example for an unknown model |
| `provider_error` | The provider or the model's host failed, or sent something unreadable |
| `provider_unreachable` | No connection, or it was lost during the reply |
| `provider_timeout` | Nothing arrived for five minutes |
| `empty_reply` | The model returned no text |
| `step_limit` | The model was still calling tools after 25 steps |
| `invalid_policy` | A policy file cannot be read; the message says which, and where in it |
| `internal_error` | Enkidu failed; the log has the details |

### Errors

Errors are [problem details](https://www.rfc-editor.org/rfc/rfc9457) with a `code` field:

| Status | `code` | Cause |
|---|---|---|
| `400` | `invalid_request` | A `spaceId` that is no space, an `agentId` that is no agent or belongs to another space, a space whose `working_folder` is not there, a message with neither `content` nor a picture, a picture that [is refused](#images-in-the-api), a `workingDirectory` that is not the full path of a folder, an unknown `answer`, an invalid `title`, an unknown `archived` filter, a `by` that is not one of the groupings, a `from` or `to` that is not a day written `yyyy-MM-dd`, a `from` after `to`, a `model` or `reasoning` that the models do not allow, a search with no word in it, a `limit` outside 1 to 1000, a body that is not JSON, a stream position that is not a number of 0 or higher, or a change to a space or an agent that cannot be made, or a `kind` or `limit` of the changes that is not allowed |
| `401` | `unauthorized` | A missing or wrong token |
| `404` | `not_found` | No such address, or no space or agent of that name to change |
| `404` | `conversation_not_found` | No such conversation |
| `404` | `turn_not_found` | No such turn in that conversation |
| `404` | `approval_not_found` | No such approval in that conversation |
| `404` | `image_not_found` | No such picture in that conversation |
| `409` | `already_exists` | The space or agent to create is already there, or the new name is taken |
| `409` | `undo_refused` | A change cannot be taken back: a file it wrote was changed or is gone, what it moved is not where it left it, the place it came from is taken, or it was undone already |
| `409` | `memory_changed` | A memory file was changed since the text to be saved was read from it |
| `409` | `key_from_environment` | The provider's key comes from an environment variable, which the app cannot change |
| `409` | `conversation_busy` | The chat has a reply being written or waiting, and is not deleted or compacted under it |
| `409` | `approval_resolved` | The approval was already answered, or its turn is over |
| `415` | `invalid_request` | A body not sent as `application/json` |
| `502` | `compaction_failed` | The summary could not be made by the cheap model |
| `502` | `models_unavailable` | The list of models could not be fetched and none is kept |
| `500` | `internal_error` | The service failed; the log has the details |

This is the response to a request without a valid token:

```json
{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.2","title":"Unauthorized","status":401,"traceId":"00-44e0d44dab53f3fb1111fac9e85f88b3-5ee9926b3c4bded5-00","code":"unauthorized"}
```
