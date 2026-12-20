import * as cp from 'node:child_process';
import * as fs from 'node:fs';
import * as os from 'node:os';
import * as path from 'node:path';
import * as vscode from 'vscode';
import { LanguageClient, LanguageClientOptions, ServerOptions, TransportKind } from 'vscode-languageclient/node';
import { dotnetToolCli, parseTemplates, standaloneCli } from './cliInstall';
import { CliInstaller } from './cliInstaller';
import { installedStandaloneVersions } from './standaloneInstaller';
import { BuildTaskDefinition, declaredTargets, ProjectManifest, projectBuildTasks, taskInvocation } from './buildTasks';
import { detectEmulator, LaunchConfiguration } from './launch';
import { BuildAndRunAdapter } from './launchSession';
import { currentEnvironment, resolveCommand } from './serverCommand';
import { missingFeatures, outdatedServerMessage } from './serverFeatures';

const languageId = 'retrosharp';
const taskType = 'retrosharp';
const debugType = 'retrosharp';
const installGuide = 'https://github.com/SuperJMN/RetroSharp/blob/master/docs/GettingStarted.md#install-retrosharp';
const dismissedOutdatedServerKey = 'retrosharp.dismissedOutdatedServer';

/** What the extension exposes to other extensions and to its tests. */
export interface RetroSharpApi {
    /** The features the running server lacks, or undefined while no server runs. */
    readonly missingFeatures: readonly string[] | undefined;
}

let client: LanguageClient | undefined;
let outputChannel: vscode.LogOutputChannel | undefined;
let globalState: vscode.Memento | undefined;
let installer: CliInstaller | undefined;
let storage = '';
let missing: readonly string[] | undefined;

export async function activate(context: vscode.ExtensionContext): Promise<RetroSharpApi> {
    globalState = context.globalState;
    storage = context.globalStorageUri.fsPath;
    outputChannel = vscode.window.createOutputChannel('RetroSharp', { log: true });
    context.subscriptions.push(outputChannel);

    installer = new CliInstaller(storage, outputChannel);
    context.subscriptions.push(vscode.commands.registerCommand('retrosharp.restartServer', () => restart()));
    context.subscriptions.push(vscode.commands.registerCommand('retrosharp.installCli', () => installCli()));
    context.subscriptions.push(vscode.commands.registerCommand('retrosharp.updateCli', () => updateCli()));
    context.subscriptions.push(vscode.commands.registerCommand('retrosharp.newGame', (request?: NewGameRequest) => newGame(request)));
    context.subscriptions.push(vscode.tasks.registerTaskProvider(taskType, { provideTasks: provideBuildTasks, resolveTask: resolveBuildTask }));
    const launches = new LaunchConfigurations();
    context.subscriptions.push(vscode.debug.registerDebugConfigurationProvider(debugType, launches));
    context.subscriptions.push(vscode.debug.registerDebugConfigurationProvider(debugType, launches, vscode.DebugConfigurationProviderTriggerKind.Dynamic));
    context.subscriptions.push(vscode.debug.registerDebugAdapterDescriptorFactory(debugType, {
        createDebugAdapterDescriptor: session => new vscode.DebugAdapterInlineImplementation(new BuildAndRunAdapter({
            cli: configuredCli(),
            project: (session.configuration as unknown as LaunchConfiguration).project,
            target: (session.configuration as unknown as LaunchConfiguration).target,
            configuredEmulator: target => configuredEmulator(target, (session.configuration as unknown as LaunchConfiguration).emulator),
            detectEmulator: target => detectEmulator(target, command => resolveCommand(command, currentEnvironment()) !== undefined),
            reportNoEmulator,
        })),
    }));
    context.subscriptions.push(vscode.workspace.onDidChangeConfiguration(event => {
        if (event.affectsConfiguration('retrosharp.server.path') || event.affectsConfiguration('retrosharp.defaultTargets')) {
            void restart();
        }
    }));

    await start();
    return {
        get missingFeatures() {
            return missing;
        },
    };
}

export async function deactivate(): Promise<void> {
    await stop();
}

async function start(): Promise<void> {
    const configuration = vscode.workspace.getConfiguration('retrosharp');
    const configured = configuration.get<string>('server.path', 'retrosharp');
    const command = locateCli();
    if (command === undefined) {
        void reportMissingServer(configured);
        return;
    }

    const serverOptions: ServerOptions = {
        command,
        args: ['lsp'],
        transport: TransportKind.stdio,
    };
    const clientOptions: LanguageClientOptions = {
        documentSelector: [{ scheme: 'file', language: languageId }],
        initializationOptions: {
            defaultTargets: configuration.get<string[]>('defaultTargets', ['gb', 'nes']),
        },
        outputChannel,
    };

    client = new LanguageClient(languageId, 'RetroSharp', serverOptions, clientOptions);
    try {
        await client.start();
    } catch (error) {
        outputChannel?.appendLine(`The RetroSharp language server did not start: ${String(error)}`);
        client = undefined;
        return;
    }

    const result = client.initializeResult;
    missing = missingFeatures(result?.capabilities);
    if (missing.length > 0) {
        void reportOutdatedServer(missing, result?.serverInfo?.version);
    }
}

/** Warns once per CLI version that the server lacks features this extension offers, until the user turns it off. */
async function reportOutdatedServer(lacking: readonly string[], version: string | undefined): Promise<void> {
    const dismissed = version ?? 'unknown';
    const message = outdatedServerMessage(lacking, version);
    outputChannel?.warn(message);
    if (globalState?.get<string>(dismissedOutdatedServerKey) === dismissed) {
        return;
    }

    const cli = locateCli();
    const update = cli !== undefined && installer?.canUpdate(cli) ? 'Update' : 'How to Update';
    const dontShowAgain = "Don't Show Again";
    const choice = await vscode.window.showWarningMessage(`RetroSharp: ${message}`, update, dontShowAgain);
    if (choice === 'Update') {
        await updateCli();
    } else if (choice === 'How to Update') {
        await vscode.env.openExternal(vscode.Uri.parse(installGuide));
    } else if (choice === dontShowAgain) {
        await globalState?.update(dismissedOutdatedServerKey, dismissed);
    }
}

/** The RetroSharp projects of each workspace folder, in path order. */
async function findProjects(): Promise<{ folder: vscode.WorkspaceFolder; projects: ProjectManifest[] }[]> {
    const manifests = await vscode.workspace.findFiles('**/{retrosharp.json,*.retrosharp.json}', '**/{node_modules,bin,obj,.retrosharp}/**');
    return (vscode.workspace.workspaceFolders ?? []).map(folder => ({
        folder,
        projects: manifests
            .filter(manifest => vscode.workspace.getWorkspaceFolder(manifest)?.uri.toString() === folder.uri.toString())
            .sort((left, right) => left.fsPath.localeCompare(right.fsPath))
            .map(manifest => ({ path: manifest.fsPath, targets: declaredTargets(readText(manifest.fsPath)) })),
    }));
}

/** A build task for every RetroSharp project in the workspace, and per target for projects with several. */
async function provideBuildTasks(): Promise<vscode.Task[]> {
    return (await findProjects()).flatMap(({ folder, projects }) => projectBuildTasks(projects, folder.uri.fsPath)
        .map(spec => buildTask(spec.definition, spec.label, folder, spec.args, spec.cwd)));
}

/**
 * Launch configurations that build a project for one target and run its ROM. F5 without a `launch.json` runs the
 * project of the active file, or the workspace's only project, asking for the target when it declares several.
 */
class LaunchConfigurations implements vscode.DebugConfigurationProvider {
    async provideDebugConfigurations(folder: vscode.WorkspaceFolder | undefined): Promise<vscode.DebugConfiguration[]> {
        const found = await findProjects();
        return found
            .filter(entry => folder === undefined || entry.folder.uri.toString() === folder.uri.toString())
            .flatMap(({ folder: owner, projects }) => projects.flatMap(project => targetsOf(project).map(target => ({
                type: debugType,
                request: 'launch',
                name: `Run ${path.relative(owner.uri.fsPath, project.path) || path.basename(project.path)} (${target})`,
                project: '${workspaceFolder}/' + path.relative(owner.uri.fsPath, project.path).split(path.sep).join('/'),
                target,
            }))));
    }

    async resolveDebugConfiguration(
        folder: vscode.WorkspaceFolder | undefined,
        configuration: vscode.DebugConfiguration): Promise<vscode.DebugConfiguration | undefined> {
        if (configuration.type === undefined && configuration.request === undefined) {
            const project = await this.projectToRun();
            if (project === undefined) {
                void vscode.window.showErrorMessage('RetroSharp: open a RetroSharp source or project to run.');
                return undefined;
            }

            Object.assign(configuration, { type: debugType, request: 'launch', name: 'Run', project: project.path });
        }

        if (typeof configuration.project !== 'string' || configuration.project.length === 0) {
            void vscode.window.showErrorMessage('RetroSharp: the launch configuration needs a project.');
            return undefined;
        }

        return configuration;
    }

    /** Completes the configuration once `${workspaceFolder}` and other variables stand for real paths. */
    async resolveDebugConfigurationWithSubstitutedVariables(
        folder: vscode.WorkspaceFolder | undefined,
        configuration: vscode.DebugConfiguration): Promise<vscode.DebugConfiguration | undefined> {
        const project = path.resolve(folder?.uri.fsPath ?? '', configuration.project as string);
        configuration.project = project;
        if (typeof configuration.target !== 'string' || configuration.target.length === 0) {
            const available = targetsOf({ path: project, targets: declaredTargets(readText(project)) });
            const target = available.length === 1
                ? available[0]
                : await vscode.window.showQuickPick(available, { placeHolder: 'Target to build and run' });
            if (target === undefined) {
                return undefined;
            }

            configuration.target = target;
        }

        return configuration;
    }

    /** The project around the active file, the active standalone source, or the workspace's only project. */
    private async projectToRun(): Promise<ProjectManifest | undefined> {
        const projects = (await findProjects()).flatMap(entry => entry.projects);
        const active = vscode.window.activeTextEditor?.document;
        if (active?.languageId === languageId && active.uri.scheme === 'file') {
            const containing = projects
                .filter(project => isInside(active.uri.fsPath, path.dirname(project.path)))
                .sort((left, right) => right.path.length - left.path.length)[0];
            return containing ?? { path: active.uri.fsPath, targets: [] };
        }

        return projects.length === 1 ? projects[0] : undefined;
    }
}

/** The targets a project declares, or the default targets for a standalone source or a manifest without any. */
function targetsOf(project: ProjectManifest): string[] {
    return project.targets.length > 0
        ? [...project.targets]
        : vscode.workspace.getConfiguration('retrosharp').get<string[]>('defaultTargets', ['gb', 'nes']);
}

/** The emulator command line the launch configuration or the target's setting chooses, if any. */
function configuredEmulator(target: string, configured: string | undefined): string | undefined {
    const setting = vscode.workspace.getConfiguration('retrosharp.emulators').get<string>(target, '');
    return [configured, setting].find((candidate): candidate is string => candidate !== undefined && candidate.trim().length > 0);
}

function reportNoEmulator(target: string): void {
    const openSettings = 'Open Settings';
    void vscode.window.showErrorMessage(
        `RetroSharp: nothing opens ${target} ROMs: no application is associated with them and no known emulator is on PATH. ` +
        `Set retrosharp.emulators.${target} to the command that runs a ROM.`,
        openSettings).then(choice => choice === openSettings
            ? vscode.commands.executeCommand('workbench.action.openSettings', `retrosharp.emulators.${target}`)
            : undefined);
}

function isInside(file: string, folder: string): boolean {
    const relative = path.relative(folder, file);
    return relative.length > 0 && !relative.startsWith('..') && !path.isAbsolute(relative);
}

function configuredCli(): string {
    return locateCli() ?? vscode.workspace.getConfiguration('retrosharp').get<string>('server.path', 'retrosharp');
}

/**
 * The CLI to run: `retrosharp.server.path` when it is set; otherwise `retrosharp` on `PATH`, then the CLI .NET's tool
 * installed in `~/.dotnet/tools` (which may not be on `PATH` yet), then a standalone CLI this extension installed.
 */
function locateCli(): string | undefined {
    const configured = vscode.workspace.getConfiguration('retrosharp').get<string>('server.path', 'retrosharp');
    const environment = currentEnvironment();
    const found = resolveCommand(expandHome(configured), environment);
    if (found !== undefined || configured.trim() !== 'retrosharp') {
        return found;
    }

    const installed = [
        dotnetToolCli(os.homedir(), process.platform),
        ...installedStandaloneVersions(storage).map(version => standaloneCli(storage, version, process.platform)),
    ];
    return installed.find(candidate => environment.isFile(candidate));
}

async function installCli(): Promise<void> {
    if (await installer?.install()) {
        void vscode.window.showInformationMessage(`RetroSharp: the CLI is installed (${locateCli() ?? 'retrosharp'}).`);
        await restart();
    }
}

async function updateCli(): Promise<void> {
    const cli = locateCli();
    if (cli === undefined) {
        await installCli();
    } else if (installer?.canUpdate(cli)) {
        if (await installer.update(cli)) {
            void vscode.window.showInformationMessage('RetroSharp: the CLI is up to date.');
            await restart();
        }
    } else {
        void vscode.window.showInformationMessage(
            `RetroSharp: ${cli} was not installed by .NET's tool or by this extension; update it the way you installed it.`);
    }
}

/** A game to create without asking, as the walkthrough and tests pass it. */
interface NewGameRequest {
    readonly template?: string;
    readonly name?: string;
    readonly parent?: string;
    readonly open?: boolean;
}

/** Creates a game from one of the CLI's templates in a new folder and opens it. */
async function newGame(request: NewGameRequest = {}): Promise<string | undefined> {
    const cli = locateCli();
    if (cli === undefined) {
        void reportMissingServer(vscode.workspace.getConfiguration('retrosharp').get<string>('server.path', 'retrosharp'));
        return undefined;
    }

    const templates = parseTemplates(cp.execFileSync(cli, ['templates', 'list']).toString());
    const template = request.template ?? (await vscode.window.showQuickPick(
        templates.map(entry => ({ label: entry.name, description: entry.description })),
        { placeHolder: 'Template for the new game' }))?.label;
    if (template === undefined) {
        return undefined;
    }

    const name = request.name ?? await vscode.window.showInputBox({
        prompt: 'Name of the game',
        value: 'MyGame',
        validateInput: value => /^[A-Za-z][A-Za-z0-9_-]*$/.test(value) ? undefined : 'Letters, digits, - and _, starting with a letter.',
    });
    if (name === undefined) {
        return undefined;
    }

    const parent = request.parent ?? (await vscode.window.showOpenDialog({
        canSelectFolders: true,
        canSelectFiles: false,
        openLabel: 'Create the game here',
        defaultUri: vscode.workspace.workspaceFolders?.[0]?.uri ?? vscode.Uri.file(os.homedir()),
    }))?.[0]?.fsPath;
    if (parent === undefined) {
        return undefined;
    }

    const folder = path.join(parent, name);
    try {
        cp.execFileSync(cli, ['templates', 'create', template, '--name', name, '--output', folder]);
    } catch (error) {
        void vscode.window.showErrorMessage(`RetroSharp: creating the game failed: ${String(error)}`);
        return undefined;
    }

    if (request.open ?? true) {
        await vscode.commands.executeCommand('vscode.openFolder', vscode.Uri.file(folder), {
            forceNewWindow: (vscode.workspace.workspaceFolders?.length ?? 0) > 0,
        });
    }

    return folder;
}

/** Runs a `retrosharp` task written in `tasks.json`. */
function resolveBuildTask(task: vscode.Task): vscode.Task | undefined {
    const definition = task.definition as BuildTaskDefinition;
    if (typeof definition.project !== 'string' || definition.project.length === 0) {
        return undefined;
    }

    const { args, cwd } = taskInvocation(definition);
    return buildTask(definition, task.name, task.scope ?? vscode.TaskScope.Workspace, args, cwd);
}

function buildTask(
    definition: BuildTaskDefinition,
    label: string,
    scope: vscode.WorkspaceFolder | vscode.TaskScope,
    args: string[],
    cwd: string): vscode.Task {
    const task = new vscode.Task(definition, scope, label, 'retrosharp', new vscode.ShellExecution(configuredCli(), args, { cwd }));
    task.group = vscode.TaskGroup.Build;
    task.presentationOptions = { reveal: vscode.TaskRevealKind.Always, clear: true };
    return task;
}

function readText(file: string): string {
    try {
        return fs.readFileSync(file, 'utf8');
    } catch {
        return '';
    }
}

async function stop(): Promise<void> {
    const running = client;
    client = undefined;
    missing = undefined;
    if (running !== undefined) {
        await running.stop();
    }
}

async function restart(): Promise<void> {
    await stop();
    await start();
}

async function reportMissingServer(configured: string): Promise<void> {
    const install = 'Install RetroSharp';
    const openSettings = 'Open Settings';
    const choice = await vscode.window.showErrorMessage(
        `RetroSharp: the command '${configured}' was not found, so diagnostics and navigation are off. ` +
        'Install the RetroSharp CLI or set retrosharp.server.path.',
        install,
        openSettings);
    if (choice === install) {
        await installCli();
    } else if (choice === openSettings) {
        await vscode.commands.executeCommand('workbench.action.openSettings', 'retrosharp.server.path');
    }
}

function expandHome(configured: string): string {
    return configured === '~' || configured.startsWith('~/') ? os.homedir() + configured.slice(1) : configured;
}
