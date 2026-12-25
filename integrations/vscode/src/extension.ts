import { spawn, type ChildProcess } from "node:child_process";
import * as path from "node:path";
import * as vscode from "vscode";
import { CloseAction, ErrorAction, LanguageClient, State } from "vscode-languageclient/node";
import { z } from "zod";

const verifyResult = z.object({
  summary: z.string(),
  ok: z.boolean(),
  allProved: z.boolean(),
  errors: z.number(),
  broken: z.number(),
});

type VerifyResult = z.infer<typeof verifyResult>;

const uriText = z.string().min(1);

const startLimit = 30_000;

const exitLimit = 1_000;

const crashWindow = 180_000;

const mostCrashes = 4;

const testName = z.string().min(1);

let sourceFiles: vscode.FileSystemWatcher | undefined;

let projectFiles: vscode.FileSystemWatcher | undefined;

let session: Session | undefined;

let output: vscode.LogOutputChannel | undefined;

export function activate(context: vscode.ExtensionContext): void {
  output = vscode.window.createOutputChannel("Agni", { log: true });
  context.subscriptions.push(
    output,
    vscode.commands.registerCommand("agni.run", (target: unknown) => runInTerminal(context, "run", target)),
    vscode.commands.registerCommand("agni.test", (target: unknown, name: unknown) => {
      const chosen = testName.safeParse(name);
      return runInTerminal(context, "test", target, chosen.success ? chosen.data : undefined);
    }),
    vscode.commands.registerCommand("agni.verify", (target: unknown) => verify(target)),
    vscode.commands.registerCommand("agni.restart", () => restart(context)),
    vscode.debug.registerDebugConfigurationProvider("agni", {
      resolveDebugConfiguration: async () => {
        await runInTerminal(context, "run", undefined);
        return undefined;
      },
    }),
    vscode.workspace.onDidChangeConfiguration(async (change) => {
      if (change.affectsConfiguration("agni.dotnetPath")) {
        await restart(context);
      }
    }),
  );
  sourceFiles = vscode.workspace.createFileSystemWatcher(anywhere("?*.agni"));
  projectFiles = vscode.workspace.createFileSystemWatcher(anywhere("{agni.toml,agni.database.json}"));
  context.subscriptions.push(sourceFiles, projectFiles);
  void restart(context);
}

export async function deactivate(): Promise<void> {
  const last = session;
  session = undefined;
  await last?.stop();
}

async function restart(context: vscode.ExtensionContext): Promise<void> {
  const previous = session;
  const next = new Session(serverFile(context, "agni-language-server.dll"));
  session = next;
  await previous?.stop();
  if (session === next && !(await next.start())) {
    void showStartFailure();
  }
}

class QuietClient extends LanguageClient {
  override error(message: string, data?: unknown): void {
    super.error(message, data, false);
  }
}

class Session {
  readonly client: LanguageClient;

  private readonly children = new Set<ChildProcess>();

  private readonly crashes: number[] = [];

  private readonly ended: Promise<"ended">;

  private end: () => void = () => undefined;

  private started = false;

  private stopped = false;

  private restartTimer: NodeJS.Timeout | undefined;

  constructor(private readonly server: string) {
    this.ended = new Promise((resolve) => {
      this.end = () => {
        resolve("ended");
      };
    });
    this.client = new QuietClient("agni", "Agni", () => this.launch(), {
      documentSelector: [{ scheme: "file", language: "agni" }],
      synchronize: { fileEvents: [sourceFiles, projectFiles].filter((watcher) => watcher !== undefined) },
      initializationFailedHandler: () => false,
      errorHandler: {
        error: () => ({ action: ErrorAction.Continue, handled: true }),
        closed: () => this.closed(),
      },
      ...(output === undefined ? {} : { outputChannel: output }),
    });
  }

  async start(): Promise<boolean> {
    let timer: NodeJS.Timeout | undefined;
    const late = new Promise<"late">((resolve) => {
      timer = setTimeout(() => {
        resolve("late");
      }, startLimit);
    });
    try {
      const outcome = await Promise.race([this.client.start().then(() => "started" as const), this.ended, late]);
      if (outcome === "started") {
        this.started = true;
        return true;
      }

      if (outcome === "ended") {
        return this.stopped;
      }

      output?.error(`'${dotnetPath()}' did not answer.`);
    } catch (error) {
      if (this.stopped) {
        return true;
      }

      output?.error(messageOf(error));
    } finally {
      clearTimeout(timer);
    }

    await this.stop();
    return false;
  }

  async stop(): Promise<void> {
    this.stopped = true;
    clearTimeout(this.restartTimer);
    this.end();
    if (this.client.state === State.Running) {
      try {
        await this.client.stop();
        await this.exited();
      } catch (error) {
        output?.error(messageOf(error));
      }
    }

    for (const child of this.children) {
      child.kill("SIGKILL");
    }
  }

  private async exited(): Promise<void> {
    const until = Date.now() + exitLimit;
    while (this.children.size > 0 && Date.now() < until) {
      await new Promise((resolve) => setTimeout(resolve, 20));
    }
  }

  private launch(): Promise<ChildProcess> {
    if (this.stopped) {
      return Promise.reject(new Error("The language server was stopped."));
    }

    const child = spawn(dotnetPath(), [this.server], { env: { ...process.env, DOTNET_NOLOGO: "1" }, stdio: "pipe" });
    this.children.add(child);
    child.once("exit", () => {
      this.children.delete(child);
    });
    return new Promise((resolve, reject) => {
      child.once("spawn", () => {
        resolve(child);
      });
      child.once("error", (error) => {
        this.children.delete(child);
        reject(error);
        if (this.started) {
          this.giveUp();
        }
      });
    });
  }

  private giveUp(): void {
    if (this.stopped) {
      return;
    }

    this.stopped = true;
    clearTimeout(this.restartTimer);
    this.end();
    for (const child of this.children) {
      child.kill("SIGKILL");
    }

    void vscode.window.showErrorMessage("The Agni language server stopped. Use the command Agni: Restart Language Server.");
  }

  private closed(): { action: CloseAction; handled: boolean } {
    const now = Date.now();
    this.crashes.push(now);
    const recent = this.crashes.filter((time) => now - time < crashWindow).length;
    if (!this.stopped && this.started && recent <= mostCrashes) {
      clearTimeout(this.restartTimer);
      this.restartTimer = setTimeout(() => {
        if (this.client.state !== State.Running) {
          this.giveUp();
        }
      }, startLimit);
      return { action: CloseAction.Restart, handled: true };
    }

    if (this.started) {
      this.giveUp();
    }

    this.end();
    return { action: CloseAction.DoNotRestart, handled: true };
  }
}

async function showStartFailure(): Promise<void> {
  const settings = "Open Setting";
  const choice = await vscode.window.showErrorMessage(
    `Agni could not start '${dotnetPath()}'. Agni needs .NET 11 or later. Install it, or set agni.dotnetPath to its full path.`,
    settings,
  );
  if (choice === settings) {
    await vscode.commands.executeCommand("workbench.action.openSettings", "agni.dotnetPath");
  }
}

async function runInTerminal(
  context: vscode.ExtensionContext,
  command: "run" | "test",
  target: unknown,
  name?: string,
): Promise<void> {
  const document = await savedDocument(target);
  if (document === undefined) {
    return;
  }

  const file = document.uri.fsPath;
  const args = [serverFile(context, "agni.dll"), command, path.basename(file)];
  if (name !== undefined) {
    args.push(name);
  }

  const task = new vscode.Task(
    { type: "agni", command, file, name: name ?? "" },
    vscode.workspace.getWorkspaceFolder(document.uri) ?? vscode.TaskScope.Workspace,
    name === undefined ? `${command} ${path.basename(file)}` : `test "${name}"`,
    "Agni",
    new vscode.ProcessExecution(dotnetPath(), args, { cwd: path.dirname(file) }),
  );
  task.presentationOptions = {
    reveal: vscode.TaskRevealKind.Always,
    panel: vscode.TaskPanelKind.Shared,
    clear: true,
    focus: command === "run",
  };
  await vscode.tasks.executeTask(task);
}

async function verify(target: unknown): Promise<void> {
  const document = await savedDocument(target);
  if (document === undefined) {
    return;
  }

  const running = session?.client;
  if (running?.state !== State.Running) {
    void vscode.window.showErrorMessage("The Agni language server is not running. Use the command Agni: Restart Language Server.");
    return;
  }

  try {
    const answer = await vscode.window.withProgress(
      {
        location: vscode.ProgressLocation.Notification,
        title: `Verifying ${path.basename(document.uri.fsPath)}`,
        cancellable: true,
      },
      async (_progress, token): Promise<VerifyResult | undefined> => {
        const reply: unknown = await running.sendRequest("agni/verify", { textDocument: { uri: document.uri.toString() } }, token);
        return verifyResult.nullable().parse(reply) ?? undefined;
      },
    );
    if (answer !== undefined) {
      await showVerified(answer);
    }
  } catch (error) {
    if (!(error instanceof vscode.CancellationError) && !isCancelled(error)) {
      output?.error(messageOf(error));
      void vscode.window.showErrorMessage(`Agni could not verify this file: ${messageOf(error)}`);
    }
  }
}

async function showVerified(result: VerifyResult): Promise<void> {
  const problems = "Show Problems";
  if (result.ok && result.errors === 0) {
    void vscode.window.showInformationMessage(result.allProved ? `Everything is proved. ${result.summary}` : result.summary);
    return;
  }

  const choice = await vscode.window.showWarningMessage(result.summary, problems);
  if (choice === problems) {
    await vscode.commands.executeCommand("workbench.actions.view.problems");
  }
}

async function savedDocument(target: unknown): Promise<vscode.TextDocument | undefined> {
  const uri = uriOf(target);
  if (uri === undefined) {
    void vscode.window.showInformationMessage("Open an .agni file first.");
    return undefined;
  }

  const document = await vscode.workspace.openTextDocument(uri);
  if (document.languageId !== "agni" || document.uri.scheme !== "file") {
    void vscode.window.showInformationMessage("Save this as an .agni file first.");
    return undefined;
  }

  const unsaved = vscode.workspace.textDocuments.filter(
    (open) => open.isDirty && open.languageId === "agni" && path.dirname(open.uri.fsPath) === path.dirname(document.uri.fsPath),
  );
  for (const open of unsaved) {
    if (!(await open.save())) {
      void vscode.window.showErrorMessage(`${path.basename(open.uri.fsPath)} could not be saved.`);
      return undefined;
    }
  }

  return document;
}

function uriOf(target: unknown): vscode.Uri | undefined {
  if (target instanceof vscode.Uri) {
    return target;
  }

  const text = uriText.safeParse(target);
  return text.success ? vscode.Uri.parse(text.data, true) : vscode.window.activeTextEditor?.document.uri;
}

function dotnetPath(): string {
  const chosen = vscode.workspace.getConfiguration("agni").get<string>("dotnetPath")?.trim();
  return chosen === undefined || chosen === "" ? "dotnet" : chosen;
}

function serverFile(context: vscode.ExtensionContext, name: string): string {
  return context.asAbsolutePath(path.join("dist", "server", name));
}

function isCancelled(error: unknown): boolean {
  const coded = z.object({ code: z.literal(-32800) }).safeParse(error);
  return coded.success;
}

function messageOf(error: unknown): string {
  return error instanceof Error ? error.message : String(error);
}

function anywhere(file: string): string {
  return path.posix.join("**", file);
}
