// Renuxcord RUST site: lists the plugin catalog this site serves (plugins/index.json).
// SPDX-License-Identifier: EUPL-1.2

(async () => {
    const list = document.getElementById("plugin-list");
    const search = document.getElementById("plugin-search");
    const count = document.getElementById("plugin-count");

    let plugins = [];
    try {
        const response = await fetch("plugins/index.json", { cache: "no-cache" });
        if (!response.ok) throw new Error(`HTTP ${response.status}`);
        plugins = (await response.json()).filter(plugin => {
            const platform = [plugin.platform ?? []].flat();
            return platform.length === 0 || platform.some(target => /^(desktop|windows)/.test(target));
        });
    } catch (error) {
        list.innerHTML = "";
        const item = document.createElement("li");
        item.className = "placeholder";
        item.textContent = "The plugin catalog couldn't be loaded. It's also listed inside Discord.";
        list.append(item);
        return;
    }

    count.textContent = String(plugins.length);

    const render = () => {
        const query = search.value.trim().toLowerCase();
        list.innerHTML = "";
        const shown = plugins.filter(
            plugin => !query || plugin.name.includes(query) || plugin.description.toLowerCase().includes(query),
        );
        for (const plugin of shown) {
            const item = document.createElement("li");
            const name = document.createElement("b");
            name.textContent = plugin.name;
            const description = document.createElement("span");
            description.textContent = plugin.description;
            item.append(name, description);
            list.append(item);
        }
        if (shown.length === 0) {
            const item = document.createElement("li");
            item.className = "placeholder";
            item.textContent = "No plugin matches that search.";
            list.append(item);
        }
    };

    search.addEventListener("input", render);
    render();
})();
