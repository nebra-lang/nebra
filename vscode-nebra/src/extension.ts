import { execFileSync } from "child_process";
import * as vscode from "vscode";
import { registerConfigSupport } from "./configSupport";
import { registerProjectCommands, runNebra } from "./projectCommands";
import { SideMarkerDecorator } from "./sideMarkers";
import {
  ExecuteCommandSignature,
  LanguageClient,
  LanguageClientOptions,
  ServerOptions,
  TransportKind,
} from "vscode-languageclient/node";

const compileFileCommand = "nebra.compileFile";

let client: LanguageClient | undefined;

function resolveCommand(name: string): string {
  if (process.platform !== "win32") return name;
  try {
    const result = execFileSync("where", [name], { encoding: "utf-8" });
    const first = result.split(/\r?\n/).find((l) => l.trim().length > 0);
    if (first) return first.trim();
  } catch {
    // fall through
  }
  return name;
}

/**
 * Hands a command to the language server. The client registers the commands the server announces
 * itself, so the extension must not register one of the same id: that makes the client drop
 * features at random. The command palette passes no file, which means the active one.
 */
async function executeServerCommand(command: string, args: unknown[], next: ExecuteCommandSignature): Promise<unknown> {
  if (command !== compileFileCommand || args.length > 0) return next(command, args);

  const active = vscode.window.activeTextEditor?.document;
  if (active?.languageId !== "nebra") {
    vscode.window.showErrorMessage("No Nebra file is open to compile.");
    return undefined;
  }
  return next(command, [active.uri.toString()]);
}

async function runTests(executable: string, uri: string, filter: string | null, root: string): Promise<void> {
  const file = vscode.Uri.parse(uri).fsPath;
  const args = filter ? ["test", file, filter] : ["test", file];
  await runNebra(executable, args, root, filter ?? "tests");
}

export async function activate(context: vscode.ExtensionContext): Promise<void> {
  const config = vscode.workspace.getConfiguration("nebra");
  const configured = config.get<string>("serverPath") || "";
  const serverPath = configured || resolveCommand("nebra") || resolveCommand("Nebra");

  const serverOptions: ServerOptions = {
    command: serverPath,
    args: ["lps"],
    transport: TransportKind.stdio,
  };

  const clientOptions: LanguageClientOptions = {
    documentSelector: [{ scheme: "file", language: "nebra" }],
    initializationOptions: vscode.workspace.getConfiguration("nebra"),
    synchronize: {
      configurationSection: "nebra",
      fileEvents: vscode.workspace.createFileSystemWatcher("**/{*.neb,nebra.toml}"),
    },
    outputChannelName: "Nebra Language Server",
    middleware: { executeCommand: executeServerCommand },
  };

  client = new LanguageClient("nebra", "Nebra Language Server", serverOptions, clientOptions);

  registerConfigSupport(context);
  registerProjectCommands(context, serverPath);

  context.subscriptions.push(
    vscode.commands.registerCommand("nebra.runTest", (uri: string, filter: string | null, root: string) =>
      runTests(serverPath, uri, filter, root),
    ),
  );

  context.subscriptions.push(
    vscode.commands.registerCommand("nebra.restartServer", async () => {
      if (!client) return;
      await client.restart();
      vscode.window.setStatusBarMessage("Nebra language server restarted", 3000);
    }),
  );

  await client.start();
  context.subscriptions.push(new SideMarkerDecorator(client));
}

export async function deactivate(): Promise<void> {
  if (client) {
    await client.stop();
    client = undefined;
  }
}
