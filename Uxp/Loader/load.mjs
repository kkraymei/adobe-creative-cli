import {createRequire} from 'node:module';
import {readFileSync} from 'node:fs';
import {fileURLToPath, pathToFileURL} from 'node:url';
import {setTimeout as sleep} from 'node:timers/promises';
import {createServer} from 'node:net';

// Use one process for both ends. Never attach to an existing developer service.
export async function load(app, manifest, port) {
  if (!await app.server.isDevToolsEnabled()) throw Error('Developer mode is disabled');
  await app.server.startServer(port);
  const client = app.client;
  await client.connect();
  try {
    for (;;) {
      const hosts = (await client.connectedApps()).filter(host => host.id === 'PS');
      if (hosts.length > 1) throw Error('Multiple Photoshop hosts');
      if (hosts.length === 1) break;
      await sleep(100);
    }
    await client.loadPlugin({manifest, apps:['PS'], breakOnStart:false});
  } finally {
    client.disconnect();
  }
}

async function main() {
  const manifest = fileURLToPath(new URL('../Photoshop/manifest.json', import.meta.url));
  const plugin = JSON.parse(readFileSync(manifest, 'utf8'));
  if (plugin.id !== 'io.github.kkraymei.adobecli.uxp' || plugin.host.app !== 'PS') throw Error('Unexpected plugin');
  const cli = createRequire(import.meta.url).resolve('@adobe-fixed-uxp/uxp-devtools-cli/package.json');
  const core = createRequire(cli).resolve('@adobe-fixed-uxp/uxp-devtools-core/package.json');
  const base = pathToFileURL(core);
  if (JSON.parse(readFileSync(core, 'utf8')).version !== '1.6.6') throw Error('Unexpected core version');
  const server = readFileSync(new URL('dist/core/service/Server.js', base), 'utf8');
  if (!server.includes("this._httpServer.listen(port, '127.0.0.1')")) throw Error('Expected loopback service');
  const {UDTApplication} = await import(new URL('dist/index.js', base));
  if (process.argv[2] === '--check') {
    console.log('UXP loader dependencies OK');
    return;
  }
  if (process.argv[2] !== '--load') throw Error('Expected --load');
  const port = 14001;
  await new Promise((resolve,reject) => {
    const probe = createServer();
    probe.once('error',reject);
    probe.listen(port,'127.0.0.1',() => probe.close(resolve));
  });
  UDTApplication.createInstance({servicePort:port});
  await load(UDTApplication.instance(), manifest, port);
}

if (process.argv[1] && pathToFileURL(process.argv[1]).href.toLowerCase() === import.meta.url.toLowerCase()) {
  setTimeout(() => process.exit(2), 61000).unref();
  main().then(() => process.exit(0), err => {console.error(err.message); process.exit(1);});
}
