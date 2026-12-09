// @description Shows people's usernames next to their nicknames and display names
// @version 0.1.0
// @author vimjoyer
// @permissions gateway
"use strict";
(() => {
  // plugins/show-me-your-name/src/index.ts
  var headerText = phoenix.platform === "windows" || phoenix.platform === "linux";
  var STYLES = {
    plain: (name) => name,
    at: (name) => `@${name}`,
    parens: (name) => `(${name})`,
    dot: (name) => `\xB7 ${name}`
  };
  var COLORS = {
    muted: 4287929252,
    light: 4292599521,
    blurple: 4283983346
  };
  var settings = phoenix.settings.define({
    ...headerText && {
      messageHeaders: {
        type: "switch",
        title: "Show in message headers",
        description: "After each author's name",
        default: true,
        onChange: (on) => sync("headers", on)
      }
    },
    memberList: {
      type: "switch",
      title: "Show in the member list",
      description: "After each member's name, and in the DM list",
      default: true,
      onChange: (on) => sync("members", on)
    },
    style: {
      type: "select",
      title: "Style",
      options: [
        { value: "plain", label: "username" },
        { value: "at", label: "@username" },
        { value: "parens", label: "(username)" },
        { value: "dot", label: "\xB7 username" }
      ],
      default: "plain",
      onChange: () => redraw()
    },
    color: {
      type: "select",
      title: "Color",
      options: [
        { value: "muted", label: "Muted gray" },
        { value: "light", label: "Light gray" },
        { value: "blurple", label: "Blurple" },
        { value: "custom", label: "Custom" }
      ],
      default: "muted",
      onChange: () => redraw()
    },
    customColor: {
      type: "text",
      title: "Custom color",
      description: "A hex color like #f0b232, used when Color is Custom",
      default: "#f0b232",
      onChange: () => redraw()
    },
    always: {
      type: "switch",
      title: "Show matching usernames",
      description: "Also when the name already is the username",
      default: false,
      onChange: () => redraw()
    }
  });
  var color = () => {
    if (settings.color !== "custom") return COLORS[settings.color];
    const hex = /^#?([0-9a-f]{6})$/i.exec(settings.customColor.trim())?.[1];
    return hex ? 4278190080 + parseInt(hex, 16) : COLORS.muted;
  };
  var RETRIES_MS = [3e3, 1e4, 3e4];
  var pad = (id) => id.padStart(20, "0");
  var plain = (padded) => padded.replace(/^0+/, "");
  var json = (path) => `json_extract(CAST(v AS TEXT), '$.${path}')`;
  var same = (a, b) => a.toLowerCase() === b.toLowerCase();
  var usernames = /* @__PURE__ */ new Map();
  var loading = /* @__PURE__ */ new Set();
  var nicked;
  var nicknamed = () => nicked ??= phoenix.stores.sql(`SELECT DISTINCT substr(k, 22) AS user FROM members WHERE ${json("nick")} IS NOT NULL`).then((rows) => new Set(rows.map(({ user }) => plain(user)))).catch((err) => {
    nicked = void 0;
    throw err;
  });
  async function cached(userId) {
    const rows = await phoenix.stores.sql(
      `SELECT ${json("username")} AS username, ${json("global_name")} AS global_name FROM users WHERE k = ? LIMIT 1`,
      pad(userId)
    ).catch(() => []);
    return rows[0];
  }
  async function load(userId) {
    let user = await cached(userId);
    for (const wait of RETRIES_MS) {
      if (user) break;
      await phoenix.sleep(wait);
      user = await cached(userId);
    }
    if (!user?.username) return;
    const differs = !!user.global_name && !same(user.global_name, user.username) || (await nicknamed()).has(userId);
    usernames.set(userId, { username: user.username, differs });
    if (usernames.size > 2e4) usernames.delete(usernames.keys().next().value);
    update(userId);
  }
  var render = ({ userId }) => {
    const known = usernames.get(userId);
    if (!known && !loading.has(userId)) {
      loading.add(userId);
      load(userId).catch(() => {
      }).finally(() => loading.delete(userId));
    }
    if (!known || !(known.differs || settings.always)) return null;
    return { text: STYLES[settings.style](known.username), color: color() };
  };
  var removers = {};
  var update = (userId) => Object.values(removers).forEach((r) => r.update?.(userId));
  var redraw = () => Object.values(removers).forEach((r) => r.update?.());
  function sync(where, enabled) {
    const current = removers[where];
    if (enabled && !current) {
      const add = where === "members" ? phoenix.ui.addMemberDecoration : phoenix.ui.addMessageHeaderDecoration;
      removers[where] = add?.({ render });
    } else if (!enabled && current) {
      current();
      delete removers[where];
    }
  }
  if (headerText) sync("headers", settings.messageHeaders ?? true);
  sync("members", settings.memberList);
  function forget(userId) {
    if (typeof userId !== "string" || !usernames.delete(userId)) return;
    update(userId);
  }
  var { guildMemberUpdate, userUpdate } = phoenix.gateway;
  if (guildMemberUpdate) {
    phoenix.on(guildMemberUpdate, (member) => {
      const id = member?.user?.id;
      if (typeof member?.nick === "string") nicked?.then((users) => users.add(id));
      forget(id);
    });
  }
  phoenix.on(userUpdate, (user) => forget(user.id));
})();
