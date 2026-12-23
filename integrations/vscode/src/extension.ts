import * as path from "node:path";
import * as vscode from "vscode";
import { LanguageClient, State, type ServerOptions } from "vscode-languageclient/node";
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

const testName = z.string().min(1);

let sourceFiles: vscode.FileSystemWatcher | undefined;

let projectFiles: vscode.FileSystemWatcher | undefined;

let client: LanguageClient | undefined;

let lifecycle: Promise<void> = Promise.resolve();

let output: vscode.LogOutputChannel | undefined;

export async function activate(context: vscode.ExtensionContext): Promise<void> {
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
  projectFiles = vscode.workspace.createFileSystemWatcher(anywhere("agni.toml"));
  context.subscriptions.push(sourceFiles, projectFiles);
  await restart(context);
}

export async function deactivate(): Promise<void> {
  await inTurn(stop);
}

function restart(context: vscode.ExtensionContext): Promise<void> {
  return inTurn(async () => {
    await stop();
    await start(context);
  });
}

function inTurn(work: () => Promise<void>): Promise<void> {
  lifecycle = lifecycle.then(work).catch((error: unknown) => {
    output?.error(messageOf(error));
  });
  return lifecycle;
}

async function start(context: vscode.ExtensionContext): Promise<void> {
  const server: ServerOptions = {
    command: dotnetPath(),
    args: [serverFile(context, "agni-language-server.dll")],
    options: { env: { ...process.env, DOTNET_NOLOGO: "1" } },
  };
  const next = new LanguageClient("agni", "Agni", server, {
    documentSelector: [{ scheme: "file", language: "agni" }],
    synchronize: { fileEvents: [sourceFiles, projectFiles].filter((watcher) => watcher !== undefined) },
    ...(output === undefined ? {} : { outputChannel: output }),
  });
  try {
    await next.start();
    client = next;
  } catch (error) {
    output?.error(messageOf(error));
    void showStartFailure();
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

async function stop(): Promise<void> {
  const running = client;
  client = undefined;
  if (running?.state === State.Running) {
    try {
      await running.stop();
    } catch (error) {
      output?.error(messageOf(error));
    }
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

  const running = client;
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
