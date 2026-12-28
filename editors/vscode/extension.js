// A small client for "forebill lsp" without other packages.
const vscode = require('vscode');
const { spawn } = require('child_process');

let server, next = 1, buffer = Buffer.alloc(0);
const waiting = new Map();
const wanted = d => d.uri.scheme === 'file' && /\.(tf|tofu|ya?ml|json|template)$/.test(d.fileName);

function send(message) {
    const body = Buffer.from(JSON.stringify({ jsonrpc: '2.0', ...message }));
    if (server?.stdin.writable) server.stdin.write(Buffer.concat([Buffer.from(`Content-Length: ${body.length}\r\n\r\n`), body]));
}
const ask = (method, params) => new Promise(done => { const id = next++; waiting.set(id, done); send({ id, method, params }); });
const range = r => new vscode.Range(r.start.line, r.start.character, r.end.line, r.end.character);
const where = d => ({ textDocument: { uri: d.uri.toString() } });

exports.activate = context => {
    server = spawn(vscode.workspace.getConfiguration('forebill').get('path'), ['lsp']);
    server.on('error', () => vscode.window.showWarningMessage('Forebill was not found. Set forebill.path in the settings.'));
    server.on('exit', () => { for (const done of waiting.values()) done(null); waiting.clear(); });
    const problems = vscode.languages.createDiagnosticCollection('forebill'), changed = new vscode.EventEmitter();
    server.stdout.on('data', data => {
        buffer = Buffer.concat([buffer, data]);
        for (;;) {
            const end = buffer.indexOf('\r\n\r\n'); if (end < 0) return;
            const size = Number(/Content-Length: (\d+)/i.exec(buffer.toString('ascii', 0, end))[1]);
            if (buffer.length < end + 4 + size) return;
            const m = JSON.parse(buffer.toString('utf8', end + 4, end + 4 + size)); buffer = buffer.subarray(end + 4 + size);
            if (m.id !== undefined) { waiting.get(m.id)?.(m.result); waiting.delete(m.id); }
            else if (m.method === 'textDocument/publishDiagnostics') problems.set(vscode.Uri.parse(m.params.uri), m.params.diagnostics.map(d => new vscode.Diagnostic(range(d.range), `${d.message} (${d.code})`, d.severity - 1)));
        }
    });
    ask('initialize', { capabilities: {} });

    const open = d => { if (wanted(d)) send({ method: 'textDocument/didOpen', params: { textDocument: { uri: d.uri.toString(), text: d.getText() } } }); };
    vscode.workspace.textDocuments.forEach(open);
    let timer;
    const files = ['tf', 'tofu', 'yaml', 'yml', 'json', 'template'].map(e => ({ scheme: 'file', pattern: `**/*.${e}` }));
    context.subscriptions.push(problems, changed,
        vscode.workspace.onDidOpenTextDocument(open),
        vscode.workspace.onDidSaveTextDocument(d => { if (wanted(d)) { send({ method: 'textDocument/didSave', params: where(d) }); changed.fire(); } }),
        vscode.workspace.onDidCloseTextDocument(d => { if (wanted(d)) send({ method: 'textDocument/didClose', params: where(d) }); }),
        vscode.workspace.onDidChangeTextDocument(e => {
            if (!wanted(e.document)) return;
            clearTimeout(timer);
            timer = setTimeout(() => { send({ method: 'textDocument/didChange', params: { ...where(e.document), contentChanges: [{ text: e.document.getText() }] } }); changed.fire(); }, 400);
        }),
        vscode.languages.registerCodeLensProvider(files, { onDidChangeCodeLenses: changed.event, provideCodeLenses: async d => (await ask('textDocument/codeLens', where(d)) ?? []).map(l => new vscode.CodeLens(range(l.range), l.command)) }),
        vscode.languages.registerHoverProvider(files, { provideHover: async (d, p) => { const h = await ask('textDocument/hover', { ...where(d), position: { line: p.line, character: p.character } }); return h && new vscode.Hover(new vscode.MarkdownString(h.contents.value)); } }),
        vscode.languages.registerCodeActionsProvider(files, { provideCodeActions: async (d, r) => (await ask('textDocument/codeAction', { ...where(d), range: { start: r.start, end: r.end } }) ?? []).map(a => {
            const fix = new vscode.CodeAction(a.title, vscode.CodeActionKind.QuickFix); fix.edit = new vscode.WorkspaceEdit();
            for (const [uri, edits] of Object.entries(a.edit.changes)) fix.edit.set(vscode.Uri.parse(uri), edits.map(e => new vscode.TextEdit(range(e.range), e.newText)));
            return fix;
        }) }));
};
exports.deactivate = () => { send({ method: 'exit' }); server?.kill(); };
