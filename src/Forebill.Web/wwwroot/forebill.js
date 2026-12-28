window.forebill = {
    // Reads the chosen files in the browser. Nothing is sent anywhere.
    async read(id) {
        const input = document.getElementById(id), out = [];
        for (const f of input.files) {
            const path = f.webkitRelativePath ? f.webkitRelativePath.split('/').slice(1).join('/') : f.name;
            if (!/\.(tf|tfvars|json)$|(^|\/)forebill\.hcl$/.test(path) || /(^|\/)(\.terraform|node_modules|\.git)\//.test(path) || f.size > 20e6) continue;
            const text = await f.text();
            if (path.endsWith('.json') && !text.includes('"resource_changes"')) continue;
            out.push({ path, text });
        }
        input.value = '';
        return out;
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
