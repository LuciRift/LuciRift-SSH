/*
 * The bridge between xterm.js and the app.
 *
 * Page -> host (chrome.webview.postMessage):
 *   { type: "ready" }                      fonts loaded, terminal open
 *   { type: "input", data }                keystrokes, already encoded
 *   { type: "resize", cols, rows }
 *   { type: "title", title }               OSC title from the remote
 *   { type: "copy", text }                 put this on the clipboard
 *   { type: "pasteRequest" }               read the clipboard and send "paste"
 *   { type: "contextMenu", x, y, hasSelection }
 *   { type: "link", url }                  open in the default browser
 *
 * Host -> page (PostWebMessageAsJson):
 *   { type: "output", data }               base64 bytes from the server
 *   { type: "paste", text }                clipboard text, already confirmed
 *   { type: "settings", ... }              see applySettings
 *   { type: "focus" } | { type: "clear" } | { type: "selectAll" } | { type: "copySelection" }
 *
 * Clipboard work happens in the host, not with navigator.clipboard: the host
 * can read and write the system clipboard without permission prompts, and
 * term.paste() then takes care of bracketed paste for whatever is running.
 *
 * Two hosts. On Windows it is WebView2: chrome.webview both ways. On Linux it
 * is Avalonia's WebKitGTK view: messages go out through invokeCSharpAction
 * (as a JSON string) and come in by the host calling
 * window.luciriftReceive(message). The message shapes are the same.
 */
(function () {
  "use strict";

  const host = window.chrome && window.chrome.webview;
  const send = (message) => {
    if (host && typeof host.postMessage === "function") host.postMessage(message);
    else if (typeof window.invokeCSharpAction === "function") window.invokeCSharpAction(JSON.stringify(message));
  };

  const settings = {
    copyOnSelect: false,
    rightClickPaste: true,
  };

  const term = new Terminal({
    allowProposedApi: true,
    allowTransparency: true,
    fontFamily: '"Geist Mono", "Cascadia Mono", Consolas, monospace',
    fontSize: 14,
    lineHeight: 1.2,
    letterSpacing: 0,
    cursorBlink: true,
    cursorStyle: "bar",
    cursorWidth: 2,
    scrollback: 10000,
    smoothScrollDuration: 80,
    rightClickSelectsWord: false,
    macOptionIsMeta: false,
    theme: {
      background: "#0B0D15",
      foreground: "#F5F7FC",
      cursor: "#619FFF",
      cursorAccent: "#04050A",
      selectionBackground: "rgba(31, 111, 235, 0.38)",
      selectionInactiveBackground: "rgba(31, 111, 235, 0.20)",
      black: "#151925",
      red: "#F87171",
      green: "#34D399",
      yellow: "#FBBF24",
      blue: "#619FFF",
      magenta: "#C084FC",
      cyan: "#22D3EE",
      white: "#A6ACC0",
      brightBlack: "#6E748C",
      brightRed: "#FCA5A5",
      brightGreen: "#6EE7B7",
      brightYellow: "#FDE68A",
      brightBlue: "#93C0FF",
      brightMagenta: "#D8B4FE",
      brightCyan: "#67E8F9",
      brightWhite: "#FFFFFF",
    },
  });

  const fit = new FitAddon.FitAddon();
  term.loadAddon(fit);
  term.loadAddon(new Unicode11Addon.Unicode11Addon());
  term.unicode.activeVersion = "11";
  term.loadAddon(new WebLinksAddon.WebLinksAddon((event, uri) => {
    // Links open only on Ctrl+click, as in Windows Terminal, so a plain
    // click in a URL can still place a selection.
    if (event.ctrlKey) send({ type: "link", url: uri });
  }));

  // ---- Clipboard -------------------------------------------------------

  function copySelection() {
    const text = term.getSelection();
    if (text) send({ type: "copy", text });
    return !!text;
  }

  function requestPaste() {
    send({ type: "pasteRequest" });
  }

  term.attachCustomKeyEventHandler((ev) => {
    if (ev.type !== "keydown") return true;
    const key = ev.key.toLowerCase();
    const ctrl = ev.ctrlKey && !ev.altKey && !ev.metaKey;

    // Copy: Ctrl+Shift+C, Ctrl+Insert.
    if ((ctrl && ev.shiftKey && key === "c") || (ctrl && !ev.shiftKey && ev.key === "Insert")) {
      ev.preventDefault();
      copySelection();
      return false;
    }

    // Ctrl+C copies when something is selected, and is SIGINT otherwise.
    if (ctrl && !ev.shiftKey && key === "c" && term.hasSelection()) {
      ev.preventDefault();
      copySelection();
      term.clearSelection();
      return false;
    }

    // Paste: Ctrl+V, Ctrl+Shift+V, Shift+Insert. preventDefault stops the
    // browser's own paste event, which would otherwise paste a second time.
    if ((ctrl && key === "v") || (ev.shiftKey && !ev.ctrlKey && ev.key === "Insert")) {
      ev.preventDefault();
      requestPaste();
      return false;
    }

    // Select all: Ctrl+Shift+A (plain Ctrl+A belongs to the shell).
    if (ctrl && ev.shiftKey && key === "a") {
      ev.preventDefault();
      term.selectAll();
      return false;
    }

    return true;
  });

  // Right-click: copy the selection if there is one, otherwise paste, the
  // way PuTTY and Windows Terminal behave. With that turned off, the host
  // shows its own menu.
  document.addEventListener("contextmenu", (ev) => {
    ev.preventDefault();
    if (settings.rightClickPaste) {
      if (term.hasSelection()) {
        copySelection();
        term.clearSelection();
      } else {
        requestPaste();
      }
    } else {
      send({ type: "contextMenu", x: ev.clientX, y: ev.clientY, hasSelection: term.hasSelection() });
    }
    term.focus();
  });

  // Middle-click pastes too, as on Linux desktops.
  document.addEventListener("auxclick", (ev) => {
    if (ev.button === 1) {
      ev.preventDefault();
      requestPaste();
    }
  });

  let selectionTimer = 0;
  term.onSelectionChange(() => {
    if (!settings.copyOnSelect) return;
    clearTimeout(selectionTimer);
    selectionTimer = setTimeout(() => { if (term.hasSelection()) copySelection(); }, 120);
  });

  // ---- Wiring ----------------------------------------------------------

  term.onData((data) => send({ type: "input", data }));
  term.onBinary((data) => send({ type: "input", data }));
  term.onResize(({ cols, rows }) => send({ type: "resize", cols, rows }));
  term.onTitleChange((title) => send({ type: "title", title }));

  function refit() {
    try {
      fit.fit();
    } catch (_) {
      // Not laid out yet.
    }
  }

  new ResizeObserver(() => refit()).observe(document.getElementById("term"));

  function decode(base64) {
    const binary = atob(base64);
    const bytes = new Uint8Array(binary.length);
    for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
    return bytes;
  }

  function applySettings(s) {
    if (typeof s.fontSize === "number") term.options.fontSize = s.fontSize;
    if (typeof s.cursorStyle === "string") term.options.cursorStyle = s.cursorStyle;
    if (typeof s.cursorBlink === "boolean") term.options.cursorBlink = s.cursorBlink;
    if (typeof s.scrollback === "number") term.options.scrollback = s.scrollback;
    if (typeof s.copyOnSelect === "boolean") settings.copyOnSelect = s.copyOnSelect;
    if (typeof s.rightClickPaste === "boolean") settings.rightClickPaste = s.rightClickPaste;
    refit();
  }

  let opened = false;

  function announce() {
    send({ type: "ready" });
    send({ type: "resize", cols: term.cols, rows: term.rows });
  }

  function receive(m) {
    if (!m || typeof m !== "object") return;
    switch (m.type) {
      case "output": term.write(decode(m.data)); break;
      case "paste": if (m.text) term.paste(m.text); term.focus(); break;
      case "settings": applySettings(m); break;
      case "focus": term.focus(); break;
      case "clear": term.clear(); break;
      case "selectAll": term.selectAll(); break;
      case "copySelection": copySelection(); break;
      // A host that attached after "ready" was sent asks again.
      case "hello": if (opened) announce(); break;
    }
  }

  if (host && typeof host.addEventListener === "function") {
    host.addEventListener("message", (ev) => receive(ev.data));
  }
  window.luciriftReceive = receive;

  // Open only once the font is in, so the cell size is measured from the
  // real face and not a fallback that is swapped in a moment later.
  const start = () => {
    term.open(document.getElementById("term"));
    refit();
    term.focus();
    opened = true;
    announce();
  };
  document.fonts.load('14px "Geist Mono"').then(start, start);
})();
