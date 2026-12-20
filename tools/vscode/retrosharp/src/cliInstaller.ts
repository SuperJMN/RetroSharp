import * as cp from 'node:child_process';
import * as fs from 'node:fs';
import * as os from 'node:os';
import * as path from 'node:path';
import * as vscode from 'vscode';
import { installRoute, ReleaseAsset, standaloneAsset, updateRoute } from './cliInstall';
import { currentEnvironment, resolveCommand } from './serverCommand';
import { fetchRelease, installedStandaloneVersions, installStandalone, latestReleaseUrl, Release } from './standaloneInstaller';

const dotnetDownload = 'https://dotnet.microsoft.com/download/dotnet/10.0';

/**
 * Installs and updates the RetroSharp CLI when the user asks, showing what runs in the RetroSharp output. With .NET it
 * uses `dotnet tool`; without it, the standalone build of the latest release when that release can be downloaded.
 */
export class CliInstaller {
    constructor(private readonly storage: string, private readonly log: vscode.LogOutputChannel | undefined) {
    }

    /** Installs the CLI. True once one is ready to use. */
    async install(): Promise<boolean> {
        if (this.hasDotnet()) {
            return this.dotnetTool('install');
        }

        const release = await this.publicRelease();
        const asset = release === undefined ? undefined : standaloneAsset(release.assets, process.platform, process.arch);
        if (release !== undefined && asset !== undefined && installRoute(process.platform, process.arch, false) === 'standalone') {
            return this.standalone(release, asset);
        }

        await this.explainDotnet();
        return false;
    }

    /** Updates the CLI at `cli` the way it was installed. True once the new version is ready. */
    async update(cli: string): Promise<boolean> {
        switch (updateRoute(cli, os.homedir(), this.storage)) {
            case 'dotnet-tool':
                return this.dotnetTool('update');
            case 'standalone': {
                const release = await this.publicRelease();
                const asset = release === undefined ? undefined : standaloneAsset(release.assets, process.platform, process.arch);
                return release !== undefined && asset !== undefined && this.standalone(release, asset);
            }
            default:
                return false;
        }
    }

    /** Whether `update` can update the CLI at `cli`, rather than leaving it to how the user installed it. */
    canUpdate(cli: string): boolean {
        return updateRoute(cli, os.homedir(), this.storage) !== 'manual';
    }

    private hasDotnet(): boolean {
        return resolveCommand('dotnet', currentEnvironment()) !== undefined;
    }

    private dotnetTool(verb: 'install' | 'update'): Thenable<boolean> {
        const args = ['tool', verb, '--global', 'RetroSharp.Tool'];
        return vscode.window.withProgress(
            { location: vscode.ProgressLocation.Notification, title: `RetroSharp: dotnet ${args.join(' ')}` },
            () => new Promise<boolean>(resolve => {
                this.log?.show(true);
                this.log?.info(`> dotnet ${args.join(' ')}`);
                const process = cp.spawn('dotnet', args, { shell: false });
                process.stdout.on('data', (chunk: Buffer) => this.log?.info(chunk.toString().trimEnd()));
                process.stderr.on('data', (chunk: Buffer) => this.log?.warn(chunk.toString().trimEnd()));
                process.on('error', error => {
                    this.log?.error(`dotnet did not start: ${error.message}`);
                    resolve(false);
                });
                process.on('exit', code => {
                    if (code !== 0) {
                        void vscode.window.showErrorMessage(`RetroSharp: dotnet tool ${verb} failed; the RetroSharp output shows why.`);
                    }

                    resolve(code === 0);
                });
            }));
    }

    private standalone(release: Release, asset: ReleaseAsset): Thenable<boolean> {
        return vscode.window.withProgress(
            { location: vscode.ProgressLocation.Notification, title: `RetroSharp: installing CLI ${release.version}`, cancellable: false },
            async progress => {
                try {
                    let reported = 0;
                    this.log?.info(`Downloading ${asset.url} into ${this.storage}`);
                    const cli = await installStandalone(asset, release.version, this.storage, process.platform, (received, total) => {
                        if (total !== undefined) {
                            const percent = Math.floor(received * 100 / total);
                            progress.report({ increment: percent - reported, message: `${percent}%` });
                            reported = percent;
                        }
                    });
                    for (const older of installedStandaloneVersions(this.storage).filter(version => version !== release.version)) {
                        fs.rmSync(path.join(this.storage, 'cli', older), { recursive: true, force: true });
                    }

                    this.log?.info(`Installed ${cli}`);
                    return true;
                } catch (error) {
                    this.log?.error(`Installing the standalone CLI failed: ${String(error)}`);
                    void vscode.window.showErrorMessage(`RetroSharp: installing the CLI failed: ${String(error)}`);
                    return false;
                }
            });
    }

    /** The latest release, when anyone can download it. */
    private async publicRelease(): Promise<Release | undefined> {
        try {
            return await fetchRelease(latestReleaseUrl);
        } catch (error) {
            this.log?.info(`No public standalone release: ${String(error)}`);
            return undefined;
        }
    }

    private async explainDotnet(): Promise<void> {
        const installDotnet = 'Install .NET';
        const choice = await vscode.window.showErrorMessage(
            'RetroSharp: installing the CLI needs the .NET 10 SDK, which provides `dotnet tool install`. ' +
            'Install .NET, restart VS Code, and choose Install RetroSharp again.',
            installDotnet);
        if (choice === installDotnet) {
            await vscode.env.openExternal(vscode.Uri.parse(dotnetDownload));
        }
    }
}
