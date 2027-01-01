# Multi-Agent Orchestrator

A Windows desktop app that puts Claude and ChatGPT to work on the same project as one team. They discuss the approach, agree on a plan, share the tasks by how much quota each has left, and review each other's result. You use your own Claude and ChatGPT plans; no API key is needed.

![A team at work: the plan, who does what, and what everyone is doing right now](docs/team.jpg)

The pictures come from the built-in demo (`--demo`), which calls no real model.

## Install

1. [Download the latest release](https://github.com/smhtpc/multi-agent-orchestrator/releases/latest) and extract the whole zip.
2. Open `MultiAgentOrchestrator.exe`. .NET is included. The program is not signed, so Windows may warn you the first time.
3. **Add account**: pick Claude or ChatGPT and sign in on the provider's own page. If the command line tool is missing, the app installs it with the provider's official installer.
4. **Choose a folder** and write what you want.

You need 64-bit Windows 10 or 11. [Git](https://git-scm.com) is needed for undoing changes, GitHub and working on several PCs.

To look around without using any quota:

```powershell
.\MultiAgentOrchestrator.exe --demo
```

## How a job runs

| Stage | What happens |
|---|---|
| Proposal | Each agent studies the project without changing it and writes its own approach |
| Debate | They criticize each other's proposal until they agree or reach the round limit |
| Plan | The one with more quota left writes the plan, the other checks it, you approve it |
| Work | Tasks that do not touch the same files run at the same time |
| Review | The one that did the least of the work checks the result and runs the tests; problems become new tasks |

If one provider runs out of quota, its tasks go to the other. If both do, the app waits for the reset and carries on by itself. *Quick reply* asks a single agent and changes nothing. A small, clear job skips the debate: one agent does it and another reviews it.

In the next message the agents go on with their own sessions, which their command line tools shorten when they get long. An agent that was not there gets the chat so far and a transcript that it can search.

## Features

### You see what everyone is doing

Every agent has a name in the language you chose, and a rank. While they work you see whether they are thinking, searching the web, reading a file or running a command, on what, and for how long. Click a name to see all steps.

When Claude or ChatGPT hands part of a task to its own subagents, they appear as assistants under the one that called them.

### Changes and GitHub

![The Changes tab: branch, commit, sync, and what the agents changed](docs/changes.jpg)

- Every run keeps a copy of the files from before. See each change line by line, and undo or redo one file or all of them. Files you edited afterwards are not touched.
- Connect the folder to a GitHub repository, choose files, commit, pull, push, and create or switch branches from the *Changes* tab. It can write the commit message for you and shows the history as a graph. The app uses the Git and the GitHub sign-in of your PC.
- Connecting never overwrites your files. If the same lines changed on both sides, nothing is changed and you are told which files. Files that may hold passwords are never committed without asking.

### Talk to the team at any time

- Write while they work. Your message reaches the agent concerned and can add or cancel tasks.
- Attach pictures and files with the paper clip, Ctrl+V or by dropping them.
- Agents ask only when a decision is yours, with choices to click where that helps. Work in the project needs no permission. The rules are those of Claude Code's auto mode: agents read any file on this PC, and ask before they write outside the project, open a network share, or delete something large. Dangerous commands, such as a force push, are blocked, and you are asked after three blocks in a row or twenty in all, unless you wrote the command yourself. In the browser and in connected apps they ask before paying, deleting, or sending something to others. The other tasks go on meanwhile.
- The *Terminal* tab is a real PowerShell in the project folder. Agents can open one too, and when a program wants a password they ask you to type it there. What you type is not stored, and a password the program hides is not shown to the agent.
- Choose the model and effort for each provider, or leave both on *Automatic* and the plan picks a level for each task.
- The lightning button turns on fast mode.

### Web, files and programs

- Both agents search the live web and open pages at every stage.
- They can look into zip, rar, 7z and tar archives.
- They can work in a real browser, in the browser tab of the side panel, with sign-ins of its own. While the window is closed they use a separate Edge or Chrome window. You do the sign-ins yourself, and you are asked before anything is sent, deleted or paid. If you do not answer within ten minutes, that step is skipped and listed with the result.
- They can open a program on your PC, look at its window and try it out. You can turn this off in the settings. Command lines, password managers and your own browser are off limits.
- Connect [MCP](https://modelcontextprotocol.io) servers once and both agents can use them. Servers that need a browser sign-in (OAuth) are not supported.
- Your own skills, commands and instruction files from `.claude` and `.codex` work in every account you add.

### Several PCs

Enter an empty, private GitHub repository under *Settings > Sync*. Chats, plans and attachments follow you to your other PCs, and you can hand a half-finished job over and continue it there. Sign-ins and settings stay on each PC. Chats are never sent to a public repository.

### Office

![The office, where every agent has a desk](docs/office.jpg)

A pixel-art office shows the team live. Walk around, click someone to see their steps, or ask them a question.

### And also

- Project memory: Claude and ChatGPT note what later chats should know in one shared list that you can read and change. Rules in `CLAUDE.md` and `AGENTS.md` hold for both.
- Token usage of a project or a chat, by kind and by task.
- Schedule jobs, for example by writing "every Monday at 9".
- Pin files, set project instructions, and keep pages and tables the agents made in their own view.
- Nine languages: English, Turkish, German, Spanish, French, Russian, Simplified Chinese, Hindi and Arabic. [Add another one](docs/DILLER.md) (guide in Turkish).

## Accounts and quota

You can add several accounts of the same provider. One per provider is active at a time, and you switch it. When the active Claude account reaches the end of its limit, the app moves on to another of your Claude accounts and the work goes on where it was; check that your plan's terms fit how you use it. ChatGPT accounts are never changed for you, because OpenAI does not let an app move between accounts to get past a limit.

Google's Antigravity CLI, which replaced Gemini CLI, can also be added. It supports one account and does not report its quota.

## Security

- The app never reads your passwords or session keys. Sign-ins stay in the folders of the providers' own tools.
- Debate and planning are read-only. During work, Codex runs in its own sandbox and Claude Code with its own automatic permission checks. Work inside the project, including installing packages, runs without questions; what Claude's own check refuses is left undone and reported.
- Claude Code judges Claude's commands with its own auto mode. The app asks you before Claude's file tools write outside the project. For Codex, its sandbox stops writing outside the project, and the app decides on what goes beyond the sandbox by reading the command. That is a fixed list, not a judgement like Claude's, so it can miss a case or stop one too many.
- Access keys you enter for connections are stored encrypted for your Windows account.
- The interface can only be reached from this PC, through the window the app opens.
- An agent's terminal runs outside the sandbox, as you. Its commands go through the same checks for dangerous steps and outside folders. The checks read the command text, so a script can do more than they see.
- Recognizing dangerous steps, such as sending or paying in the browser, is not perfect. Watch the page when important accounts are involved.

Your data is in `%USERPROFILE%\.multi-agent-orchestrator`.

## Build it yourself

With the .NET 10 SDK:

```powershell
dotnet publish src/App -c Release -o dist
```

```powershell
dotnet test tests/Core.Tests
```

- `src/Core`: engine, providers, quota and task sharing. To add a provider, implement `IProvider` and add it to the list in `src/App/Program.cs`.
- `src/App`: local server, interface (`wwwroot`) and the window (`electron`). The build downloads Electron once and checks it against a fixed SHA-256.
- `office-sim`: the pixel-art office, which reads the [live event stream](docs/EVENTS.md) (in Turkish).

## License

[MIT](LICENSE). The fonts in `office-sim/fonts` are under the SIL Open Font License, and xterm.js, which draws the terminal, is under the [MIT license](src/App/wwwroot/xterm/LICENSE). This is an independent project, not made or endorsed by Anthropic or OpenAI.
