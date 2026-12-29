'use strict';
/* Diff pane. The host (MainWindow) sends file lists and contents; this page only draws them.
   Editors are expensive, so only cards near the viewport own one and they are reused while scrolling. */
(() => {
  const LINE_HEIGHT = 19;
  const MAX_EDITOR_HEIGHT = 3000; // longer files scroll inside their card
  const MAX_IDLE_EDITORS = 6;
  const KIND_LABELS = { added: 'Added', deleted: 'Deleted', renamed: 'Renamed' };
  const EXTRA_LANGUAGES = {
    xml: ['.csproj', '.props', '.targets', '.config', '.xaml', '.slnx', '.resx', '.nuspec', '.vbproj', '.sqlproj'],
    razor: ['.razor', '.cshtml'],
    json: ['.jsonc', '.webmanifest'],
  };

  const root = document.getElementById('files');
  const send = message => window.chrome?.webview?.postMessage(message);
  const options = { layout: 'sideBySide', ignoreWhitespace: false, dark: false };
  let monaco, view = { id: 0, mode: 'stack' }, cards = [], observer, pointer = null, modelCount = 0;
  const idleEditors = { diff: [], plain: [] };

  const el = (tag, className, text) => {
    const node = document.createElement(tag);
    if (className) node.className = className;
    if (text !== undefined) node.textContent = text;
    return node;
  };

  // ---------------------------------------------------------------- editors

  const sharedOptions = () => ({
    readOnly: true, domReadOnly: true, automaticLayout: true, links: false, fontSize: 13, lineHeight: LINE_HEIGHT,
    minimap: { enabled: false }, scrollBeyondLastLine: false, renderValidationDecorations: 'off',
    stickyScroll: { enabled: false }, contextmenu: false, occurrencesHighlight: 'off',
    scrollbar: { alwaysConsumeMouseWheel: false }, unicodeHighlight: { ambiguousCharacters: false },
  });

  function createDiffEditor() {
    const host = el('div', 'editor two-sided');
    const editor = monaco.editor.createDiffEditor(host, {
      ...sharedOptions(), originalEditable: false, useInlineViewWhenSpaceIsLimited: false,
      renderMarginRevertIcon: false, renderGutterMenu: false,
    });
    const entry = { host, editor, card: null, pool: idleEditors.diff };
    const resized = () => entry.card?.fit();
    editor.getModifiedEditor().onDidContentSizeChange(resized);
    editor.onDidUpdateDiff(() => entry.card?.diffReady());
    return entry;
  }

  /** Shows a new or deleted file. The diff editor sees the missing side as one empty line and marks it as changed. */
  function createPlainEditor() {
    const host = el('div', 'editor');
    const code = monaco.editor.create(host, { ...sharedOptions(), model: null });
    const decorations = code.createDecorationsCollection();
    const entry = { host, card: null, pool: idleEditors.plain };
    // The parts of the diff editor that cards use.
    entry.editor = {
      getModifiedEditor: () => code,
      getLineChanges: () => [{ modifiedStartLineNumber: 1 }],
      updateOptions: value => code.updateOptions(value),
      dispose: () => code.dispose(),
      setModel: models => {
        decorations.clear();
        const deleted = models?.original.getValueLength() > 0;
        const model = models && (deleted ? models.original : models.modified);
        code.setModel(model);
        if (!model) return;
        const lines = model.getLineCount();
        const last = model.getLineLength(lines) === 0 ? lines - 1 : lines; // the end of the file is not a line
        if (last > 0) decorations.set([{
          range: new monaco.Range(1, 1, last, 1),
          options: {
            isWholeLine: true, className: deleted ? 'removed-line' : 'added-line',
            marginClassName: deleted ? 'removed-line' : 'added-line',
            linesDecorationsClassName: deleted ? 'removed-sign' : 'added-sign',
          },
        }]);
        queueMicrotask(() => entry.card?.diffReady());
      },
    };
    code.onDidContentSizeChange(() => entry.card?.fit());
    return entry;
  }

  function language(path) {
    const name = path.slice(path.lastIndexOf('/') + 1).toLowerCase();
    return Object.keys(EXTRA_LANGUAGES).find(id => EXTRA_LANGUAGES[id].some(ext => name.endsWith(ext)));
  }

  function createModel(text, path) {
    const uri = monaco.Uri.from({ scheme: 'inmemory', authority: `m${++modelCount}`, path: '/' + path });
    return monaco.editor.createModel(text, language(path), uri);
  }

  // ---------------------------------------------------------------- cards

  class Card {
    constructor(file, previous) {
      this.file = file;
      this.contents = null;
      this.entry = null;
      this.requested = false;
      this.waiting = [];
      this.build();
      if (!previous) return;
      this.scrollTop = previous.scrollTop;
      if (previous.body.style.height) this.setHeight(parseFloat(previous.body.style.height));
      if (previous.collapsed && !previous.file.viewed) this.collapse(true);
    }

    /** Same contents in a new view: a request that was still open is dropped, so allow a new one. */
    refresh(file) {
      this.requested = false;
      if (file.viewed !== this.file.viewed) this.setViewed(file.viewed);
      return this;
    }

    build() {
      const { file } = this;
      this.element = el('section', 'card');
      this.element.setAttribute('aria-label', file.path);
      const header = el('header');
      this.toggle = el('button', 'toggle');
      this.toggle.setAttribute('aria-label', 'Collapse or expand file');
      this.toggle.onclick = () => this.collapse(!this.collapsed);

      const names = el('div', 'names');
      const open = el('button', '', file.path.slice(file.path.lastIndexOf('/') + 1));
      open.onclick = () => send({ type: 'open', key: file.path });
      names.append(open, el('div', 'path', file.oldPath ? `${file.oldPath} \u2192 ${file.path}` : file.path));

      header.append(this.toggle, names);
      this.note = el('span', 'kind');
      this.note.hidden = true;
      header.append(this.note);
      if (KIND_LABELS[file.kind]) header.append(el('span', 'kind', KIND_LABELS[file.kind]));
      if (file.added) header.append(el('span', 'plus', `+${file.added}`));
      if (file.removed) header.append(el('span', 'minus', `\u2212${file.removed}`));

      const viewed = el('label', 'viewed');
      this.checkbox = el('input');
      this.checkbox.type = 'checkbox';
      this.checkbox.checked = file.viewed;
      this.checkbox.onchange = () => {
        this.setViewed(this.checkbox.checked);
        send({ type: 'viewed', key: file.path, value: this.checkbox.checked });
      };
      viewed.append(this.checkbox, 'Viewed');
      header.append(viewed);

      this.body = el('div', 'body');
      this.setHeight(Math.min(MAX_EDITOR_HEIGHT, (file.added + file.removed + 8) * LINE_HEIGHT));
      this.element.append(header, this.body);
      if (file.viewed && view.mode === 'stack') this.collapse(true);
    }

    get oneSided() { return this.file.kind === 'added' || this.file.kind === 'deleted'; }

    get onlyRenamed() { return this.file.kind === 'renamed' && !this.file.added && !this.file.removed; }

    get collapsed() { return this.element.classList.contains('collapsed'); }

    collapse(value) {
      this.element.classList.toggle('collapsed', value);
      this.toggle.setAttribute('aria-expanded', String(!value));
      if (value) this.release();
      else if (this.near) this.show();
    }

    setViewed(value) {
      this.checkbox.checked = this.file.viewed = value;
      if (view.mode === 'stack') this.collapse(value);
    }

    setHeight(height) {
      if (view.mode === 'stack') this.body.style.height = `${height}px`;
    }

    message(text, action, onAction) {
      this.release();
      const box = el('div', 'message', text);
      if (action) {
        const button = el('button', '', action);
        button.onclick = onAction;
        box.append(document.createElement('br'), button);
      }
      this.body.replaceChildren(box);
      this.body.style.height = '';
      this.settled();
    }

    /** Called when the card comes near the viewport. */
    show() {
      if (this.collapsed || this.entry || this.hasMessage) return;
      const { file } = this;
      if (file.binary) {
        this.hasMessage = true;
        this.message('This is a binary file, so its contents are not shown.');
      } else if (this.onlyRenamed && view.mode === 'stack') {
        this.hasMessage = true;
        this.message('The file was renamed without content changes.');
      } else if (this.contents) {
        this.attach();
      } else if (!this.requested) {
        this.load(view.mode === 'single'); // a file opened by itself is always shown, however large
      }
    }

    load(force) {
      this.requested = true;
      send({ type: 'load', id: view.id, key: this.file.path, force });
    }

    receive(message) {
      this.requested = false;
      if (message.error || message.binary || message.large) {
        this.hasMessage = true;
        if (message.error) this.message(message.error, 'Try again', () => this.retry(false));
        else if (message.binary) this.message('This is a binary file, so its contents are not shown.');
        else this.message('This file is large, so it is not shown automatically.', 'Load diff', () => this.retry(true));
        return;
      }
      this.contents = { old: message.old, new: message.new };
      if (this.near && !this.collapsed) this.attach();
    }

    retry(force) {
      this.hasMessage = false;
      this.body.replaceChildren(el('div', 'message', 'Loading\u2026'));
      this.load(force);
    }

    attach() {
      if (this.entry) return;
      const entry = this.oneSided
        ? idleEditors.plain.pop() ?? createPlainEditor()
        : idleEditors.diff.pop() ?? createDiffEditor();
      this.entry = entry;
      this.ready = false;
      entry.host.style.visibility = 'hidden';
      this.body.replaceChildren(entry.host);
      this.models = {
        original: createModel(this.contents.old, this.file.oldPath ?? this.file.path),
        modified: createModel(this.contents.new, this.file.path),
      };
      this.applyOptions();
      entry.editor.setModel(this.models);
      entry.card = this;
    }

    updateEditor(changes) {
      this.entry?.editor.updateOptions({
        ...changes,
        // For one side, the other gets Monaco's smallest width, which diff.css moves out of view.
        // Monaco resets this to 0.5 on every update that leaves it out.
        splitViewDefaultRatio: { left: 0.9, right: 0.1 }[options.layout] ?? 0.5,
      });
    }

    applyOptions() {
      this.updateEditor({
        renderSideBySide: options.layout !== 'inline',
        // The overview shows only the changes, a file opened by itself is shown completely.
        hideUnchangedRegions: {
          enabled: view.mode === 'stack', contextLineCount: 3, minimumLineCount: 3, revealLineCount: 20,
        },
        enableSplitViewResizing: options.layout === 'sideBySide',
        ignoreTrimWhitespace: options.ignoreWhitespace,
        renderOverviewRuler: view.mode === 'single' && options.layout !== 'left',
      });
    }

    release() {
      const { entry } = this;
      if (!entry) return;
      this.scrollTop = entry.editor.getModifiedEditor().getScrollTop();
      this.entry = null;
      entry.card = null;
      entry.editor.setModel(null);
      this.models.original.dispose();
      this.models.modified.dispose();
      entry.host.remove();
      if (entry.pool.length < MAX_IDLE_EDITORS) entry.pool.push(entry);
      else entry.editor.dispose();
    }

    changes() { return this.entry?.editor.getLineChanges() ?? []; }

    diffReady() {
      this.ready = true;
      this.entry.host.style.visibility = '';
      const onlyWhitespace = options.ignoreWhitespace && !this.onlyRenamed && this.changes().length === 0;
      this.note.hidden = !onlyWhitespace;
      this.note.textContent = 'Only whitespace changes';
      this.fit();
      if (this.scrollTop) {
        this.entry.editor.getModifiedEditor().setScrollTop(this.scrollTop);
        this.scrollTop = 0;
      }
      this.settled();
    }

    fit() {
      if (!this.ready || !this.entry) return;
      const height = this.entry.editor.getModifiedEditor().getContentHeight();
      const fits = view.mode === 'stack' && height <= MAX_EDITOR_HEIGHT;
      if (this.entry.fits !== fits) {
        this.entry.fits = fits;
        this.updateEditor({
          scrollbar: {
            vertical: fits ? 'hidden' : 'auto', verticalScrollbarSize: fits ? 0 : 14, alwaysConsumeMouseWheel: false,
          },
        });
      }
      this.setHeight(Math.max(LINE_HEIGHT, Math.min(MAX_EDITOR_HEIGHT, height)));
    }

    settled() { this.waiting.splice(0).forEach(resolve => resolve()); }

    whenSettled() {
      if (this.hasMessage || (this.entry && this.ready)) return Promise.resolve();
      return new Promise(resolve => {
        this.waiting.push(resolve);
        this.near = true;
        this.show();
      });
    }

    dispose() { this.release(); this.settled(); }
  }

  // ---------------------------------------------------------------- views

  function show(message) {
    observer?.disconnect();
    const keep = message.keepPosition ? root.scrollTop : 0;
    // On a refresh, cards of unchanged files stay as they are and changed ones keep their size and scroll position.
    const old = new Map(message.keepPosition && message.mode === view.mode ? cards.map(card => [card.file.path, card]) : []);
    const reuse = file => old.get(file.path)?.file.version === file.version ? old.get(file.path) : null;
    const reused = new Set(message.files.map(reuse));
    cards.filter(card => !reused.has(card)).forEach(card => card.dispose());
    view = { id: message.id, mode: message.mode };
    pointer = null;
    root.className = message.mode;
    cards = message.files.map(file => reuse(file)?.refresh(file) ?? new Card(file, old.get(file.path)));
    root.replaceChildren(...cards.map(card => card.element));
    if (message.text) root.append(el('div', 'message', message.text));

    const byElement = new Map(cards.map(card => [card.element, card]));
    observer = new IntersectionObserver(entries => {
      for (const entry of entries) {
        const card = byElement.get(entry.target);
        card.near = entry.isIntersecting;
        if (card.near) card.show(); else card.release();
      }
    }, { root, rootMargin: '800px 0px' });
    cards.forEach(card => observer.observe(card.element));
    root.scrollTop = keep;

    if (message.mode === 'single' && message.startAt) goToChange(message.startAt === 'last' ? -1 : 1);
  }

  /** Index of the card at the top of the viewport. */
  function currentCard() {
    const top = root.getBoundingClientRect().top + 24;
    const index = cards.findIndex(card => card.element.getBoundingClientRect().bottom > top);
    return index < 0 ? cards.length - 1 : index;
  }

  function scrollToCard(card, offset = 0) {
    root.scrollTop += card.element.getBoundingClientRect().top - root.getBoundingClientRect().top + offset;
  }

  function goToFile(direction) {
    if (view.mode === 'single') { send({ type: 'file', direction }); return; }
    if (!cards.length) return;
    const current = pointer?.card ?? currentCard();
    const next = Math.max(0, Math.min(cards.length - 1, current + direction));
    pointer = { card: next, change: -1 };
    scrollToCard(cards[next]);
  }

  async function goToChange(direction) {
    if (!cards.length) return;
    const id = view.id;
    let index = pointer?.card ?? currentCard();
    let change = pointer ? pointer.change + direction : null;

    for (; index >= 0 && index < cards.length; index += direction, change = null) {
      const card = cards[index];
      if (card.collapsed) continue;
      if (view.mode === 'stack' && !card.ready && !card.hasMessage) scrollToCard(card);
      await card.whenSettled();
      if (view.id !== id) return;
      const count = card.hasMessage || card.onlyRenamed ? 1 : card.changes().length;
      change ??= direction > 0 ? 0 : count - 1;
      if (change < 0 || change >= count) continue;
      pointer = { card: index, change };
      reveal(card, change);
      return;
    }
    if (view.mode === 'single') send({ type: 'file', direction, startAt: direction > 0 ? 'first' : 'last' });
  }

  function reveal(card, index) {
    if (card.hasMessage || !card.changes().length) { scrollToCard(card); return; }
    const editor = card.entry.editor.getModifiedEditor();
    const line = Math.max(1, card.changes()[index].modifiedStartLineNumber);
    editor.setPosition({ lineNumber: line, column: 1 });
    editor.revealLineInCenterIfOutsideViewport(line);
    if (view.mode === 'stack') {
      const top = editor.getTopForLineNumber(line) - editor.getScrollTop();
      scrollToCard(card, Math.max(0, top - root.clientHeight / 3));
    }
  }

  // ---------------------------------------------------------------- host messages

  function applyOptions(message) {
    Object.assign(options, message);
    document.documentElement.classList.toggle('dark', options.dark);
    document.documentElement.dataset.layout = options.layout;
    monaco.editor.setTheme(options.dark ? 'nextdiffer-dark' : 'nextdiffer-light');
    cards.forEach(card => card.applyOptions());
    pointer = null;
  }

  function receive(message) {
    switch (message.type) {
      case 'options': applyOptions(message.value); break;
      case 'show': show(message); break;
      case 'content':
        if (message.id === view.id) cards.find(card => card.file.path === message.key)?.receive(message);
        break;
      case 'viewed': cards.find(card => card.file.path === message.key)?.setViewed(message.value); break;
      case 'change': goToChange(message.direction); break;
      case 'file': goToFile(message.direction); break;
    }
  }

  for (const type of ['wheel', 'pointerdown']) root.addEventListener(type, () => {
    if (view.mode === 'stack') pointer = null;
  }, { capture: true, passive: true });

  window.addEventListener('keydown', event => {
    const action = {
      F1: () => send({ type: 'help' }), F5: () => send({ type: 'refresh' }), F8: goToChange, F9: goToFile,
    }[event.key];
    if (!action) return;
    event.preventDefault();
    event.stopPropagation();
    action(event.shiftKey ? -1 : 1);
  }, true);

  require.config({ paths: { vs: 'monaco/vs' } });
  require(['vs/editor/editor.main'], loaded => {
    monaco = loaded?.editor ? loaded : window.monaco;
    monaco.editor.defineTheme('nextdiffer-light', {
      base: 'vs', inherit: true, rules: [],
      colors: {
        'diffEditor.insertedLineBackground': '#dff6dd99', 'diffEditor.insertedTextBackground': '#9fd89f80',
        'diffEditor.removedLineBackground': '#fde7e999', 'diffEditor.removedTextBackground': '#f1a5ab80',
      },
    });
    monaco.editor.defineTheme('nextdiffer-dark', {
      base: 'vs-dark', inherit: true, rules: [],
      colors: {
        'editor.background': '#201f1e',
        'diffEditor.insertedLineBackground': '#2ea04326', 'diffEditor.insertedTextBackground': '#2ea04359',
        'diffEditor.removedLineBackground': '#f8514926', 'diffEditor.removedTextBackground': '#f8514959',
      },
    });
    window.nextdiffer = { receive, stats: () => ({
      cards: cards.length, live: cards.filter(c => c.entry).length, idle: idleEditors.diff.length + idleEditors.plain.length,
      models: monaco.editor.getModels().length, pointer, top: root.scrollTop,
    }) };
    window.chrome?.webview?.addEventListener('message', event => receive(event.data));
    send({ type: 'ready' });
  });
})();
