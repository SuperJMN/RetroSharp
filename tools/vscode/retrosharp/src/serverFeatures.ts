/** A language feature the extension relies on `retrosharp lsp` for, and the server capability that announces it. */
export interface ServerFeature {
    readonly capability: string;
    readonly name: string;
}

/** The features a CLI older than this extension may lack, in the order the warning names them. */
export const expectedFeatures: readonly ServerFeature[] = [
    { capability: 'completionProvider', name: 'completion' },
    { capability: 'signatureHelpProvider', name: 'signature help' },
    { capability: 'semanticTokensProvider', name: 'semantic highlighting' },
];

/** The names of the expected features whose capability the server did not announce. */
export function missingFeatures(capabilities: object | undefined): string[] {
    const announced = (capabilities ?? {}) as Record<string, unknown>;
    return expectedFeatures
        .filter(feature => announced[feature.capability] === undefined || announced[feature.capability] === null || announced[feature.capability] === false)
        .map(feature => feature.name);
}

/** The warning for a server that lacks features, naming its version when it reports one. */
export function outdatedServerMessage(missing: readonly string[], version: string | undefined): string {
    const features = missing.length === 1
        ? missing[0]
        : `${missing.slice(0, -1).join(', ')} and ${missing[missing.length - 1]}`;
    const cli = version === undefined ? 'The installed RetroSharp CLI' : `The installed RetroSharp CLI (${version})`;
    return `${cli} does not provide ${features}. Update it to get them.`;
}
