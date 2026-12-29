(function () {
  'use strict';

  const fs = require('fs');

  const PLUGIN_ID = 'io.github.kkraymei.adobecli.uxp';
  const VERSION = '0.1.0';
  const PROTOCOL = 1;
  const HEARTBEAT_MS = 1000;
  const POLL_MS = 30;
  const startedAt = Date.now();

  function resolveRoot() {
    let env = null;
    try {
      env = typeof process !== 'undefined' ? process.env : null;
    } catch (_) {}
    if (env && typeof env.APPDATA === 'string' && env.APPDATA) {
      return env.APPDATA.replace(/[\\/]+$/, '') + '\\AdobeCLI';
    }
    const home = env && (env.USERPROFILE || env.HOME);
    if (typeof home === 'string' && home) {
      return home.replace(/[\\/]+$/, '') + '\\AppData\\Roaming\\AdobeCLI';
    }
    try {
      const os = require('os');
      if (os && typeof os.homedir === 'function') {
        const directory = os.homedir();
        if (typeof directory === 'string' && directory) {
          return directory.replace(/[\\/]+$/, '') + '\\AppData\\Roaming\\AdobeCLI';
        }
      }
    } catch (_) {}
    throw new Error('AdobeCLI cannot resolve the user profile. Check APPDATA or USERPROFILE.');
  }

  const ROOT = resolveRoot();
  const READY = ROOT + '\\uxp-ps-ready.json';
  const READY_TMP = ROOT + '\\uxp-ps-ready.tmp';
  const REQUEST = ROOT + '\\uxp-ps-request.json';
  const RUNNING = ROOT + '\\uxp-ps-request.running';
  const RESPONSE = ROOT + '\\uxp-ps-response.json';
  const RESPONSE_TMP = ROOT + '\\uxp-ps-response.tmp';
  const LOG = ROOT + '\\uxp-ps.log';

  function basename(value) {
    const clean = String(value).replace(/[\\/]+$/, '');
    return clean.slice(Math.max(clean.lastIndexOf('\\'), clean.lastIndexOf('/')) + 1);
  }

  function dirname(value) {
    const clean = String(value).replace(/[\\/]+$/, '');
    const slash = Math.max(clean.lastIndexOf('\\'), clean.lastIndexOf('/'));
    return slash < 0 ? '' : clean.slice(0, slash) || clean.charAt(0);
  }

  function extname(value) {
    const name = basename(value);
    const dot = name.lastIndexOf('.');
    return dot > 0 ? name.slice(dot) : '';
  }

  function isAbsolute(value) {
    return typeof value === 'string' && (/^[A-Za-z]:[\\/]/.test(value) || /^\\\\[^\\]+\\[^\\]+/.test(value));
  }

  let photoshop = null;
  let photoshopError = null;
  try { photoshop = require('photoshop'); } catch (e) { photoshopError = e; }

  let logEnabled = false;
  let stopping = false;
  let busy = false;
  let heartbeatTimer = null;
  let pollTimer = null;

  function text(value, limit) {
    return String(value == null ? '' : value)
      .replace(/[\x00-\x1f\x7f]+/g, ' ').replace(/\s+/g, ' ').trim()
      .slice(0, limit || 160);
  }

  function errorText(error) {
    return text(error && error.message ? error.message : error, 160) || 'Unknown error';
  }

  function log(kind, detail) {
    if (!logEnabled) return;
    try {
      const line = new Date().toISOString() + ' [' + kind + '] ' + text(detail, 360);
      fs.writeFileSync(LOG, line + '\n', { encoding: 'utf-8', flag: 'a' });
    } catch (_) {}
  }

  function logError(where, error) {
    log('ERROR', where + ': ' + errorText(error));
  }

  function detectUxpVersion() {
    const candidates = [];
    try {
      const versions = typeof process !== 'undefined' ? process.versions : null;
      if (versions) candidates.push(versions.uxp, versions.uxpRuntime);
    } catch (_) {}
    try {
      const uxp = require('uxp');
      if (uxp) {
        if (uxp.versions) candidates.push(uxp.versions.uxp, uxp.versions.uxpRuntime);
        candidates.push(uxp.version);
      }
    } catch (_) {}
    for (let i = 0; i < candidates.length; i++) {
      if (typeof candidates[i] === 'string' && candidates[i].trim()) return text(candidates[i], 40);
    }
    return '';
  }

  const uxpVersion = detectUxpVersion();

  async function writeAtomic(target, temporary, value) {
    fs.writeFileSync(temporary, JSON.stringify(value), { encoding: 'utf-8' });
    await fs.rename(temporary, target);
  }

  function isMissing(error) {
    const code = error && (error.code || error.name);
    const message = String(error && error.message ? error.message : error || '');
    return code === 'ENOENT' || code === -2 || code === '-2' || /ENOENT|no such file|not found|cannot find/i.test(message);
  }

  async function exists(file) {
    try {
      await fs.lstat(file);
      return true;
    } catch (e) {
      if (isMissing(e)) return false;
      throw e;
    }
  }

  async function readText(file) {
    if (typeof fs.readFile === 'function') return await fs.readFile(file, { encoding: 'utf-8' });
    return fs.readFileSync(file, { encoding: 'utf-8' });
  }

  async function heartbeat() {
    const now = Date.now();
    await writeAtomic(READY, READY_TMP, {
      id: PLUGIN_ID,
      protocol: PROTOCOL,
      host: 'PS',
      version: VERSION,
      startedAt: startedAt,
      heartbeatAt: now,
      uxpVersion: uxpVersion || ''
    });
  }

  function prop(object, key) {
    try { return object == null ? undefined : object[key]; } catch (_) { return undefined; }
  }

  function normalizeId(value) {
    if (value === undefined || value === null) return null;
    if (typeof value === 'number') return Number.isFinite(value) ? value : String(value);
    return typeof value === 'string' ? value : String(value);
  }

  function toPixels(value) {
    if (typeof value === 'number') return Number.isFinite(value) ? value : null;
    if (typeof value === 'string' && value.trim()) {
      const parsed = Number(value);
      return Number.isFinite(parsed) ? parsed : null;
    }
    if (value && typeof value.as === 'function') {
      try {
        const pixels = Number(value.as('px'));
        return Number.isFinite(pixels) ? pixels : null;
      } catch (_) {}
    }
    return null;
  }

  function normalizeDocument(document) {
    const rawName = prop(document, 'name');
    let saved = prop(document, 'saved');
    if (typeof saved !== 'boolean') {
      const docPath = prop(document, 'path');
      const fullName = prop(document, 'fullName');
      if (typeof docPath === 'string') saved = docPath.length > 0;
      else if (typeof fullName === 'string') saved = fullName.length > 0;
      else if (fullName && typeof prop(fullName, 'fsName') === 'string') saved = prop(fullName, 'fsName').length > 0;
      else saved = false;
    }
    return {
      id: normalizeId(prop(document, 'id')),
      name: rawName === undefined || rawName === null ? '' : String(rawName),
      width: toPixels(prop(document, 'width')),
      height: toPixels(prop(document, 'height')),
      saved: saved
    };
  }

  function requirePhotoshop() {
    if (!photoshop || !photoshop.app) throw new Error('Photoshop API unavailable');
    return photoshop;
  }

  function getDocuments(app) {
    const documents = app.documents;
    if (!documents || typeof documents.length !== 'number') throw new Error('Documents unavailable');
    return documents;
  }

  function getActive(app) {
    try { return app.activeDocument || null; } catch (_) { return null; }
  }

  function hostVersion() {
    try {
      const host = prop(require('uxp'), 'host');
      const candidates = [prop(host, 'version'), prop(host, 'appVersion'), prop(require('uxp'), 'appVersion')];
      for (let i = 0; i < candidates.length; i++) {
        const value = candidates[i];
        if (value !== undefined && value !== null && String(value).trim()) return String(value).trim();
      }
    } catch (_) {}
    return null;
  }

  function readStatus() {
    const app = requirePhotoshop().app;
    const documents = getDocuments(app);
    const active = getActive(app);
    const direct = prop(app, 'version');
    const version = direct !== undefined && direct !== null && String(direct).trim()
      ? String(direct).trim()
      : hostVersion();
    return {
      version: version,
      count: documents.length,
      active: active ? normalizeDocument(active) : null
    };
  }

  function readDocs() {
    const documents = getDocuments(requirePhotoshop().app);
    const result = [];
    for (let i = 0; i < documents.length; i++) result.push(normalizeDocument(documents[i]));
    return { documents: result };
  }

  const KIND_BY_NUMBER = {
    0: 'any', 1: 'pixel', 2: 'adjustment', 3: 'text', 4: 'vector', 5: 'smartObject',
    6: 'video', 7: 'group', 8: 'threeD', 9: 'gradient', 10: 'pattern',
    11: 'solidColor', 12: 'background'
  };

  function normalizeKind(layer) {
    let raw = prop(layer, 'kind');
    const typeName = prop(layer, 'typename');
    if (typeof raw === 'number') return KIND_BY_NUMBER[raw] || String(raw);
    if (typeof raw === 'string' && /^\d+$/.test(raw.trim())) {
      return KIND_BY_NUMBER[Number(raw.trim())] || raw.trim();
    }
    if (raw !== undefined && raw !== null) {
      const name = raw.trim().split('.').pop().toLowerCase().replace(/[^a-z0-9]/g, '');
      const aliases = {
        normal: 'pixel', pixel: 'pixel', adjustment: 'adjustment', text: 'text', vector: 'vector',
        shape: 'vector', smartobject: 'smartObject', video: 'video', group: 'group', layerset: 'group',
        threed: 'threeD', gradient: 'gradient', pattern: 'pattern', solidcolor: 'solidColor', background: 'background'
      };
      return aliases[name] || text(raw, 40).toLowerCase();
    }
    return typeName === 'LayerSet' ? 'group' : 'unknown';
  }

  function readLayers() {
    const active = getActive(requirePhotoshop().app);
    if (!active) throw new Error('No active document');
    const rows = [];

    function walk(parent, depth) {
      const children = parent.layers;
      if (!children || typeof children.length !== 'number') return;
      for (let i = 0; i < children.length; i++) {
        const layer = children[i];
        const kind = normalizeKind(layer);
        const name = prop(layer, 'name');
        const visible = prop(layer, 'visible');
        rows.push({
          id: normalizeId(prop(layer, 'id')),
          name: name === undefined || name === null ? '' : String(name),
          depth: depth,
          visible: typeof visible === 'boolean' ? visible : null,
          kind: kind
        });
        if (kind === 'group' || prop(layer, 'typename') === 'LayerSet' || Array.isArray(prop(layer, 'layers'))) {
          walk(layer, depth + 1);
        }
      }
    }

    walk(active, 0);
    return { document: normalizeId(prop(active, 'id')), layers: rows };
  }

  function toActionId(value) {
    const id = normalizeId(value);
    if (typeof id === 'number') return id;
    const numeric = Number(id);
    return id !== null && id !== '' && Number.isFinite(numeric) ? numeric : id;
  }

  function documentIds(app) {
    const ids = {};
    const documents = getDocuments(app);
    for (let i = 0; i < documents.length; i++) ids[String(normalizeId(prop(documents[i], 'id')))] = true;
    return ids;
  }

  function newDocumentAfter(app, before) {
    const documents = getDocuments(app);
    for (let i = 0; i < documents.length; i++) {
      if (!before[String(normalizeId(prop(documents[i], 'id')))]) return documents[i];
    }
    return null;
  }

  function fileUrl(nativePath) {
    let value = nativePath.replace(/\\/g, '/');
    if (value.charAt(0) !== '/') value = '/' + value;
    const encoded = value.split('/').map(function (part, index) {
      return index === 1 && /^[A-Za-z]:$/.test(part) ? part : encodeURIComponent(part);
    }).join('/');
    return 'file://' + encoded;
  }

  async function duplicateDocument(original, originalId, before) {
    let firstError = null;
    let copy = null;
    if (typeof original.duplicate === 'function') {
      try {
        const returned = await original.duplicate();
        if (returned && !before[String(normalizeId(prop(returned, 'id')))]) copy = returned;
      } catch (e) { firstError = e; }
    }
    const app = requirePhotoshop().app;
    if (!copy) copy = newDocumentAfter(app, before);
    if (copy) return copy;
    try {
      await photoshop.action.batchPlay([{
        _obj: 'duplicate',
        _target: { _ref: 'document', _id: originalId }
      }], {});
    } catch (e) { if (!firstError) firstError = e; }
    copy = newDocumentAfter(app, before);
    if (copy) return copy;
    throw firstError || new Error('Cannot duplicate document');
  }

  async function exportDocument(request) {
    const ps = requirePhotoshop();
    if (!ps.core || typeof ps.core.executeAsModal !== 'function' || !ps.action || typeof ps.action.batchPlay !== 'function') {
      throw new Error('Export API unavailable');
    }
    const destination = request.value;
    if (!isAbsolute(destination)) throw new Error('Invalid output path');
    const extension = extname(destination).toLowerCase();
    const png = extension === '.png';
    if (!png && extension !== '.jpg' && extension !== '.jpeg') throw new Error('Unsupported export format');
    const maximumWidth = request.width === undefined || request.width === null ? 0 : Number(request.width);
    if (!Number.isFinite(maximumWidth) || maximumWidth < 0) throw new Error('Invalid width');
    if (await exists(destination)) throw new Error('Output exists');

    return ps.core.executeAsModal(async function () {
      const app = ps.app;
      const original = getActive(app);
      if (!original) throw new Error('No active document');
      if (request.doc && String(normalizeId(prop(original, 'id'))) !== String(request.doc)) throw new Error('Document changed');

      const originalKey = String(normalizeId(prop(original, 'id')));
      const originalId = toActionId(prop(original, 'id'));
      const originalWidth = toPixels(prop(original, 'width'));
      const originalHeight = toPixels(prop(original, 'height'));
      if (!(originalWidth > 0) || !(originalHeight > 0)) throw new Error('Invalid document size');

      const before = documentIds(app);
      let entry = null;
      let created = false;
      let saved = false;
      let copy = null;

      try {
        let uxp = null;
        try { uxp = require('uxp'); } catch (_) {}
        const localFileSystem = uxp && uxp.storage && uxp.storage.localFileSystem;
        if (!localFileSystem || typeof localFileSystem.getEntryWithUrl !== 'function' || typeof localFileSystem.createSessionToken !== 'function') {
          throw new Error('File system API unavailable');
        }
        const folder = await localFileSystem.getEntryWithUrl(fileUrl(dirname(destination)));
        if (!folder || typeof folder.createFile !== 'function') throw new Error('Output folder not found');
        entry = await folder.createFile(basename(destination), { overwrite: false });
        created = true;
        const token = await localFileSystem.createSessionToken(entry);
        if (!token) throw new Error('Cannot access output file');

        copy = await duplicateDocument(original, originalId, before);
        const copyId = toActionId(prop(copy, 'id'));
        const copyKey = String(normalizeId(prop(copy, 'id')));
        if (copyKey === originalKey) throw new Error('Cannot duplicate document');

        if (maximumWidth > 0 && originalWidth > maximumWidth) {
          const width = Math.max(1, Math.floor(maximumWidth));
          const height = Math.max(1, Math.round(originalHeight * width / originalWidth));
          await ps.action.batchPlay([
            { _obj: 'select', _target: { _ref: 'document', _id: copyId } },
            {
              _obj: 'imageSize',
              width: { _unit: 'pixelsUnit', _value: width },
              height: { _unit: 'pixelsUnit', _value: height },
              interpolation: { _enum: 'interpolationType', _value: 'bicubicAutomatic' }
            }
          ], {});
        }

        await ps.action.batchPlay([
          { _obj: 'select', _target: { _ref: 'document', _id: copyId } },
          { _obj: 'flattenImage' }
        ], {});

        const format = png
          ? { _obj: 'PNGFormat' }
          : { _obj: 'JPEG', extendedQuality: 11, matteType: { _enum: 'matteColor', _value: 'white' } };
        await ps.action.batchPlay([
          { _obj: 'select', _target: { _ref: 'document', _id: copyId } },
          { _obj: 'save', documentID: copyId, in: { _kind: 'local', _path: token }, as: format },
          { _obj: 'select', _target: { _ref: 'document', _id: originalId } }
        ], {});
        saved = true;

        const width = toPixels(prop(copy, 'width'));
        const height = toPixels(prop(copy, 'height'));
        if (width === null || height === null) throw new Error('Cannot read output size');
        return { file: destination, width: width, height: height };
      } catch (e) {
        if (created && !saved) {
          try { await fs.unlink(destination); } catch (cleanupError) {
            if (!isMissing(cleanupError)) logError('remove incomplete output', cleanupError);
          }
        }
        throw e;
      } finally {
        if (copy) {
          const copyKey = String(normalizeId(prop(copy, 'id')));
          const copyId = toActionId(prop(copy, 'id'));
          try {
            if (documentIds(app)[copyKey]) {
              await ps.action.batchPlay([
                { _obj: 'select', _target: { _ref: 'document', _id: copyId } },
                { _obj: 'close', saving: { _enum: 'saving', _value: 'no' } },
                { _obj: 'select', _target: { _ref: 'document', _id: originalId } }
              ], { dialogOptions: 'dontDisplay' });
            }
          } catch (cleanupError) { logError('close export copy', cleanupError); }
        }
        try {
          if (documentIds(app)[originalKey]) {
            await ps.action.batchPlay([{ _obj: 'select', _target: { _ref: 'document', _id: originalId } }], {});
          }
        } catch (cleanupError) { logError('restore original document', cleanupError); }
      }
    }, { commandName: 'AdobeCLI export' });
  }

  async function executeAction(request) {
    if (typeof request.action !== 'string' || !request.action) throw new Error('Invalid action');
    if (request.action === 'status') return readStatus();
    if (request.action === 'docs') return readDocs();
    if (request.action === 'layers') return readLayers();
    if (request.action === 'export') return await exportDocument(request);
    throw new Error('Unsupported action');
  }

  function isObject(value) {
    return value !== null && typeof value === 'object' && !Array.isArray(value);
  }

  function diagnostic(request, response, elapsed, written) {
    const id = request && request.id !== undefined ? text(request.id, 80) : '-';
    const action = request && typeof request.action === 'string' ? text(request.action, 40) : '-';
    let line = 'id=' + id + ' action=' + action + ' ok=' + response.ok + ' ms=' + elapsed + ' written=' + written;
    if (!response.ok) line += ' error=' + text(response.error, 140);
    return line;
  }

  async function handleClaimed() {
    const claimTime = Date.now();
    let request = null;
    let response = null;
    try {
      const raw = String(await readText(RUNNING)).replace(/^\uFEFF/, '');
      try { request = JSON.parse(raw); } catch (_) { request = null; }
      if (!isObject(request)) {
        response = { id: null, ok: false, error: 'Invalid request' };
      } else {
        const id = request.id === undefined ? null : request.id;
        const expires = Number(request.expires);
        if (!Number.isFinite(expires)) {
          response = { id: id, ok: false, error: 'Invalid request' };
        } else if (Date.now() > expires) {
          response = { id: id, ok: false, error: 'Request expired' };
        } else {
          try {
            const result = await executeAction(request);
            if (!isObject(result)) throw new Error('Invalid action result');
            response = { id: id, ok: true, result: result };
          } catch (e) {
            response = { id: id, ok: false, error: errorText(e) };
          }
        }
      }
    } catch (e) {
      response = { id: request && request.id !== undefined ? request.id : null, ok: false, error: 'Cannot read request' };
      logError('read request', e);
    }

    let written = false;
    try {
      await writeAtomic(RESPONSE, RESPONSE_TMP, response);
      written = true;
    } catch (e) {
      logError('write response', e);
    }
    try {
      await fs.unlink(RUNNING);
    } catch (e) {
      if (!isMissing(e)) logError('remove running', e);
    }
    log('REQUEST', diagnostic(request, response, Date.now() - claimTime, written));
  }

  async function poll() {
    if (stopping || busy) return;
    busy = true;
    try {
      if (await exists(RUNNING)) return;
      if (!(await exists(REQUEST))) return;
      try {
        await fs.rename(REQUEST, RUNNING);
      } catch (e) {
        if (!isMissing(e)) logError('claim request', e);
        return;
      }
      try {
        await handleClaimed();
      } catch (e) {
        logError('request handler', e);
      }
    } catch (e) {
      logError('poll', e);
    } finally {
      busy = false;
    }
  }

  function stop(reason) {
    if (stopping) return;
    stopping = true;
    try { if (heartbeatTimer !== null) clearInterval(heartbeatTimer); } catch (_) {}
    try { if (pollTimer !== null) clearInterval(pollTimer); } catch (_) {}
    log('END', 'reason=' + reason + ' busy=' + busy);
  }

  async function initialize() {
    logEnabled = typeof fs.writeFileSync === 'function';
    let rootError = null;
    try {
      await fs.mkdir(ROOT, { recursive: true });
    } catch (e) {
      try { await fs.lstat(ROOT); } catch (checkError) { rootError = checkError; }
    }
    let stale = 'none';
    let cleanupError = null;
    try {
      if (await exists(RUNNING)) {
        await fs.unlink(RUNNING);
        stale = 'removed';
      }
    } catch (e) { stale = 'error'; cleanupError = e; }

    const fsShape = ['readFile', 'readFileSync', 'writeFile', 'writeFileSync', 'rename', 'mkdir', 'unlink', 'lstat']
      .map(function (name) { return name + '=' + typeof fs[name]; }).join(',');
    log('START', 'version=' + VERSION + ' uxp=' + (uxpVersion || 'unknown') + ' staleRunning=' + stale + ' api=' + (photoshop ? 'ok' : 'unavailable') + ' fs={' + fsShape + '}');
    if (rootError) { logError('prepare root', rootError); return; }
    if (cleanupError) logError('cleanup running', cleanupError);
    if (photoshopError) logError('load photoshop', photoshopError);
    try { await heartbeat(); } catch (e) { logError('heartbeat', e); }
    heartbeatTimer = setInterval(function () {
      if (stopping) return;
      heartbeat().catch(function (e) { logError('heartbeat', e); });
    }, HEARTBEAT_MS);
    pollTimer = setInterval(async function () {
      try { await poll(); } catch (e) { busy = false; logError('poll', e); }
    }, POLL_MS);
    poll().catch(function (e) { busy = false; logError('poll', e); });
  }

  if (typeof window !== 'undefined' && window && typeof window.addEventListener === 'function') {
    window.addEventListener('beforeunload', function () { stop('unload'); });
  }

  initialize().catch(function (e) { logError('initialize', e); });
}());
