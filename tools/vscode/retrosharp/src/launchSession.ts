import * as cp from 'node:child_process';
import * as path from 'node:path';
import * as vscode from 'vscode';
import { emulatorInvocation, systemOpener, writtenRom } from './launch';

/** Everything a run needs once VS Code has resolved the launch configuration. */
export interface RunPlan {
    /** The CLI that builds the game. */
    readonly cli: string;
    /** The project manifest or standalone source, as an absolute path. */
    readonly project: string;
    readonly target: string;
    /** The emulator command line the configuration or the settings choose for the target, if any. */
    readonly configuredEmulator: (target: string) => string | undefined;
    /** A known emulator for the target found on `PATH`, if any. */
    readonly detectEmulator: (target: string) => string | undefined;
    /** Tells the user that no emulator runs the target and how to choose one. */
    readonly reportNoEmulator: (target: string) => void;
}

/**
 * A debug adapter without a debugger: launching builds the project for one target and opens the ROM in an emulator:
 * the configured one, else the application the system associates with the ROM, else a known emulator on `PATH`. The
 * session lasts while an emulator it started runs, and stopping the session closes it; a ROM the system opened ends the
 * session at once, as the system's application is not the session's to follow.
 */
export class BuildAndRunAdapter implements vscode.DebugAdapter {
    private readonly sent = new vscode.EventEmitter<vscode.DebugProtocolMessage>();
    private sequence = 1;
    private child: cp.ChildProcess | undefined;
    private ended = false;

    readonly onDidSendMessage = this.sent.event;

    constructor(private readonly plan: RunPlan) {
    }

    handleMessage(message: vscode.DebugProtocolMessage): void {
        const request = message as { type?: string; seq: number; command: string };
        if (request.type !== 'request') {
            return;
        }

        switch (request.command) {
            case 'initialize':
                this.respond(request, { supportsConfigurationDoneRequest: true, supportsTerminateRequest: true });
                this.emit('initialized');
                break;
            case 'launch':
                this.respond(request);
                void this.run();
                break;
            case 'threads':
                this.respond(request, { threads: [] });
                break;
            case 'terminate':
            case 'disconnect':
                this.stopChild();
                this.respond(request);
                this.end();
                break;
            default:
                this.respond(request);
                break;
        }
    }

    dispose(): void {
        this.stopChild();
        this.sent.dispose();
    }

    private async run(): Promise<void> {
        const cwd = path.dirname(this.plan.project);
        this.print(`Building ${path.basename(this.plan.project)} for ${this.plan.target}...\n`);
        const build = await this.capture(this.plan.cli, ['--target', this.plan.target, path.basename(this.plan.project)], cwd);
        if (this.ended) {
            return;
        }

        if (build.exitCode !== 0) {
            this.print(`The build failed (exit code ${build.exitCode}).\n`, 'stderr');
            this.end();
            return;
        }

        const rom = writtenRom(build.output, cwd);
        if (rom === undefined) {
            this.print('The build did not report the ROM it wrote.\n', 'stderr');
            this.end();
            return;
        }

        const configured = this.plan.configuredEmulator(this.plan.target);
        if (configured === undefined) {
            const opener = systemOpener(process.platform, rom);
            const opened = await this.capture(opener.command, opener.args, cwd, false);
            if (this.ended) {
                return;
            }

            if (opened.exitCode === 0) {
                this.print(`Opened ${rom} with the application the system associates with it.\n`);
                this.end();
                return;
            }
        }

        const commandLine = configured ?? this.plan.detectEmulator(this.plan.target);
        const invocation = commandLine === undefined ? undefined : emulatorInvocation(commandLine, rom);
        if (invocation === undefined || this.ended) {
            if (invocation === undefined) {
                this.plan.reportNoEmulator(this.plan.target);
            }

            this.end();
            return;
        }

        this.print(`Running ${rom} in ${invocation.command}.\n`);
        const emulator = cp.spawn(invocation.command, invocation.args, { cwd, stdio: 'ignore' });
        this.child = emulator;
        emulator.on('error', error => {
            this.print(`${invocation.command} did not start: ${error.message}\n`, 'stderr');
            this.end();
        });
        emulator.on('exit', () => this.end());
    }

    /** Runs a process, echoing its output to the debug console unless told not to, and collects that output. */
    private capture(command: string, args: string[], cwd: string, echo = true): Promise<{ exitCode: number | null; output: string }> {
        return new Promise(resolve => {
            let output = '';
            const process = cp.spawn(command, args, { cwd });
            this.child = process;
            const collect = (category: string) => (chunk: Buffer) => {
                const text = chunk.toString();
                output += text;
                if (echo) {
                    this.print(text, category);
                }
            };
            process.stdout.on('data', collect('stdout'));
            process.stderr.on('data', collect('stderr'));
            process.on('error', error => {
                if (echo) {
                    this.print(`${command} did not start: ${error.message}\n`, 'stderr');
                }

                resolve({ exitCode: -1, output });
            });
            process.on('close', exitCode => {
                this.child = undefined;
                resolve({ exitCode, output });
            });
        });
    }

    private stopChild(): void {
        this.child?.kill();
        this.child = undefined;
    }

    private end(): void {
        if (!this.ended) {
            this.ended = true;
            this.emit('terminated');
        }
    }

    private print(output: string, category = 'console'): void {
        this.emit('output', { category, output });
    }

    private respond(request: { seq: number; command: string }, body?: object): void {
        this.sent.fire({ seq: this.sequence++, type: 'response', request_seq: request.seq, success: true, command: request.command, body } as vscode.DebugProtocolMessage);
    }

    private emit(event: string, body?: object): void {
        this.sent.fire({ seq: this.sequence++, type: 'event', event, body } as vscode.DebugProtocolMessage);
    }
}
