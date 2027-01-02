window.forebill = {
    // Reads the chosen files in the browser. Nothing is sent anywhere.
    async read(id) {
        const input = document.getElementById(id), out = [];
        for (const f of input.files) {
            const path = f.webkitRelativePath ? f.webkitRelativePath.split('/').slice(1).join('/') : f.name;
            const other = /\.html?$|(^|\/)appsettings(\.[\w-]+)?\.json$|(^|\/)package\.json$|(^|\/)settings(\/[^/]+)?\.py$|(^|\/)application(-[\w-]+)?\.(properties|ya?ml)$|(^|\/)requirements[\w.-]*\.txt$|(^|\/)(Dockerfile|Containerfile)(\.[^/]*)?$|\.Dockerfile$|\.dockerignore$|(^|\/)\.env\.(example|sample|template|dist)$|\.github\/workflows\/[^/]+\.ya?ml$|(^|\/)\.gitlab-ci\.ya?ml$|(^|\/)azure-pipelines[^/]*\.ya?ml$|\.azure-pipelines\/.+\.ya?ml$|(^|\/)(docker-)?compose([.-][^/]*)?\.ya?ml$|\.sql$|nginx.*\.conf(\.template)?$|(^|\/)(default\.conf|conf\.d\/.*\.conf)(\.template)?$|\.nginx$|(^|\/)sites-(available|enabled)\/[^/]+$/i.test(path);
            if (/(^|\/)(node_modules|\.git)\//.test(path)) continue;
            // Only the presence of a lock file counts.
            if (/(^|\/)(package-lock\.json|npm-shrinkwrap\.json|yarn\.lock|pnpm-lock\.yaml|bun\.lockb?)$|^(\.github\/)?(dependabot\.ya?ml|renovate\.json5?)$|^\.renovaterc(\.json)?$/.test(path)) { out.push({ path, text: '' }); continue; }
            if (other && f.size > 1e6 || !other && !/\.(tf|tofu|tfvars|tfstate|hcl|json|ya?ml|template)$/.test(path) || /(^|\/)(node_modules|\.git)\//.test(path) || /(package-lock\.json|\.lock\.hcl)$/.test(path) || f.size > 20e6) continue;
            const text = await f.text();
            if (!other && /\.(json|ya?ml|template)$/.test(path) && !/resource_changes|terraform_version|format_version|AWS::|deploymentTemplate|urn:pulumi:|apiVersion|"Modules"/i.test(text)) continue;
            out.push({ path, text });
        }
        input.value = '';
        return out;
    },
    // The files are packed into the part of the address after #, which browsers do not send to a server.
    async share(json) {
        const packed = await new Response(new Blob([json]).stream().pipeThrough(new CompressionStream('deflate-raw'))).arrayBuffer();
        let s = ''; for (const b of new Uint8Array(packed)) s += String.fromCharCode(b);
        const url = location.origin + location.pathname + '#s=' + btoa(s).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
        return url.length > 60000 ? '' : url;
    },
    async shared() {
        if (!location.hash.startsWith('#s=')) return null;
        try {
            const raw = Uint8Array.from(atob(location.hash.slice(3).replace(/-/g, '+').replace(/_/g, '/')), c => c.charCodeAt(0));
            const reader = new Blob([raw]).stream().pipeThrough(new DecompressionStream('deflate-raw')).getReader(), parts = []; let size = 0;
            for (;;) { const { done, value } = await reader.read(); if (done) break; if ((size += value.length) > 5e6) throw 0; parts.push(value); }
            return await new Blob(parts).text();
        } catch { return ''; } finally { history.replaceState(null, '', location.pathname); }
    },
    toHash() { if (location.hash) document.getElementById(location.hash.slice(1))?.scrollIntoView(); },
    async copy(text) { try { await navigator.clipboard.writeText(text); return true; } catch { return false; } },
    save(name, text) {
        const a = document.createElement('a');
        a.href = URL.createObjectURL(new Blob([text], { type: 'text/plain' }));
        a.download = name; a.click();
        setTimeout(() => URL.revokeObjectURL(a.href), 1000);
    }
};
