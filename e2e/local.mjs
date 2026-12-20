/**
 * Runs the end-to-end suite on this computer without Docker:  npm run local [-- <Playwright arguments>]
 *
 * Everything is temporary and separate from the development setup: a PostgreSQL cluster of its own (port 5455, deleted at the end), the
 * API published in a temporary folder (port 8190) and the production build of the website (port 4390). Your own database is never used.
 * Needs PostgreSQL with PostGIS installed, the .NET SDK and Node.js.
 *
 * `npm run integration` uses the same temporary PostgreSQL for the integration tests of the API (those that start a real Redis are left to GitHub).
 *
 * What nginx does in production is done here by a small server that reads the same security headers file. The cached map tile relay is
 * the one thing it does not have: E2E_LOCAL skips that test.
 */
import { spawn, spawnSync } from 'node:child_process';
import { randomBytes } from 'node:crypto';
import { createReadStream, existsSync, mkdtempSync, readFileSync, readdirSync, rmSync, statSync, writeFileSync } from 'node:fs';
import http from 'node:http';
import net from 'node:net';
import { tmpdir } from 'node:os';
import path from 'node:path';

const PG_PORT = 5455;
const API_PORT = 8190;
const WEB_PORT = 4390;
const E2E = import.meta.dirname;
const ROOT = path.dirname(E2E);
const WEB = path.join(ROOT, 'src/frontend/keke-beauty-web');
const work = mkdtempSync(path.join(tmpdir(), 'keke-e2e-'));
const secret = (bytes) => randomBytes(bytes).toString('base64');

function run(command, args, options = {}) {
  const result = spawnSync(command, args, { stdio: 'inherit', ...options });
  if (result.status !== 0) {
    throw new Error(`${path.basename(command)} ${args[0]} failed (${result.status ?? result.error?.message})`);
  }
}

function postgresBin() {
  const base = 'C:/Program Files/PostgreSQL';
  const versions = existsSync(base) ? readdirSync(base).sort((a, b) => Number(b) - Number(a)) : [];
  const version = versions.find((v) => existsSync(`${base}/${v}/share/extension/postgis.control`));
  if (!version) {
    throw new Error('PostgreSQL with PostGIS was not found in C:/Program Files/PostgreSQL.');
  }
  return `${base}/${version}/bin`;
}

/** The headers nginx adds in production, read from its own file so that the tests check the real ones. */
function securityHeaders() {
  const file = readFileSync(path.join(WEB, 'docker/security-headers.conf'), 'utf8');
  return [...file.matchAll(/^add_header (\S+) (?:"([^"]*)"|(\S+)) always;/gm)]
    .map(([, name, quoted, bare]) => [name, (quoted ?? bare).replaceAll('$host', 'localhost').replace('$csp_map_tiles', 'https://tile.openstreetmap.org').replace(/ ?\$\w+/g, '')])
    .filter(([, value]) => value);
}

const TYPES = {
  '.html': 'text/html; charset=utf-8', '.js': 'text/javascript', '.css': 'text/css', '.json': 'application/json', '.svg': 'image/svg+xml',
  '.png': 'image/png', '.ico': 'image/x-icon', '.woff2': 'font/woff2', '.webmanifest': 'application/manifest+json', '.webp': 'image/webp',
};

function serve(dist) {
  const headers = securityHeaders();
  const isApi = (url) => /^\/(api|hubs|health)(\/|$|\?)/.test(url);
  const forward = (request) => ({
    port: API_PORT, method: request.method, path: request.url,
    headers: { ...request.headers, 'x-forwarded-for': request.socket.remoteAddress, 'x-forwarded-proto': 'http' },
  });
  const server = http.createServer((request, response) => {
    if (isApi(request.url)) {
      const upstream = http.request(forward(request), (answer) => {
        const { server: _server, ...rest } = answer.headers;
        response.writeHead(answer.statusCode, rest);
        answer.pipe(response);
      });
      upstream.on('error', () => response.headersSent || response.writeHead(502).end());
      request.pipe(upstream);
      return;
    }
    const wanted = path.join(dist, path.normalize(decodeURIComponent(new URL(request.url, 'http://x').pathname)));
    const isFile = wanted.startsWith(dist) && existsSync(wanted) && statSync(wanted).isFile();
    const file = isFile ? wanted : path.join(dist, 'index.html');
    response.writeHead(200, [...headers, ['Content-Type', TYPES[path.extname(file)] ?? 'application/octet-stream']].flat());
    createReadStream(file).pipe(response);
  });
  // Live updates (SignalR) go through a WebSocket.
  server.on('upgrade', (request, socket, head) => {
    const upstream = net.connect(API_PORT, '127.0.0.1', () => {
      const lines = Object.entries(request.headers).map(([name, value]) => `${name}: ${value}`);
      upstream.write(`${request.method} ${request.url} HTTP/1.1\r\n${lines.join('\r\n')}\r\n\r\n`);
      upstream.write(head);
      upstream.pipe(socket).pipe(upstream);
    });
    upstream.on('error', () => socket.destroy());
    socket.on('error', () => upstream.destroy());
  });
  return new Promise((resolve) => server.listen(WEB_PORT, () => resolve(server)));
}

async function ready(url, process_) {
  for (let i = 0; i < 120; i += 1) {
    if (process_.exitCode !== null) {
      throw new Error(`The API stopped: see ${path.join(work, 'api.log')}`);
    }
    if (await fetch(url).then((r) => r.ok, () => false)) {
      return;
    }
    await new Promise((resolve) => setTimeout(resolve, 1000));
  }
  throw new Error(`${url} does not answer`);
}

const pg = postgresBin();
const data = path.join(work, 'pgdata');
let api;
let web;
let pgStarted = false;
let code = 1;
try {
  console.log('1/4 Temporary PostgreSQL');
  // Trusted, but only from this computer, for the minutes the suite lasts; nothing but test data goes in.
  run(`${pg}/initdb.exe`, ['-D', data, '-U', 'keke', '-A', 'trust', '-E', 'UTF8', '--locale=C', '--locale-provider=icu', '--icu-locale=fr'], { stdio: 'ignore' });
  run(`${pg}/pg_ctl.exe`, ['-D', data, '-w', '-l', path.join(work, 'pg.log'), '-o', `-p ${PG_PORT} -c listen_addresses=localhost -c fsync=off`, 'start'], { stdio: 'ignore' });
  pgStarted = true;
  run(`${pg}/createdb.exe`, ['-h', 'localhost', '-p', String(PG_PORT), '-U', 'keke', 'kekebeauty']);

  if (process.argv[2] === 'integration') {
    const tests = path.join(ROOT, 'src/backend/tests/KekeBeauty.IntegrationTests');
    const filter = ['FullyQualifiedName!~RedisBackplaneTests&FullyQualifiedName!~Two_servers_sharing_redis&FullyQualifiedName!~The_counter_expires_by_itself', ...process.argv.slice(3)].join('&');
    const result = spawnSync('dotnet', ['test', tests, '-c', 'Release', '--nologo', '--filter', filter], {
      stdio: 'inherit',
      env: { ...process.env, KEKE_TEST_DATABASE: `Host=localhost;Port=${PG_PORT};Database=kekebeauty;Username=keke` },
    });
    code = result.status ?? 1;
    throw new Error('Integration tests finished.');
  }

  console.log('2/4 Website (production build)');
  const dist = path.join(work, 'web');
  run(process.execPath, [path.join(WEB, 'node_modules/@angular/cli/bin/ng.js'), 'build', '--output-path', dist], { cwd: WEB, stdio: ['ignore', 'ignore', 'inherit'] });

  console.log('3/4 API');
  run('dotnet', ['publish', path.join(ROOT, 'src/backend/src/KekeBeauty.Api'), '-c', 'Release', '-o', path.join(work, 'api'), '-v', 'q', '--nologo']);
  const origin = `http://localhost:${WEB_PORT}`;
  const { openSync } = await import('node:fs');
  const log = openSync(path.join(work, 'api.log'), 'w');
  api = spawn('dotnet', ['KekeBeauty.Api.dll'], {
    cwd: path.join(work, 'api'),
    stdio: ['ignore', log, log],
    env: {
      ...process.env,
      ASPNETCORE_ENVIRONMENT: 'Development',
      ASPNETCORE_URLS: `http://localhost:${API_PORT}`,
      // Every setting that the user secrets of this computer may hold is given here, so that none of them is used.
      ConnectionStrings__Default: `Host=localhost;Port=${PG_PORT};Database=kekebeauty;Username=keke`,
      Storage__Provider: 'Disk',
      Storage__Path: path.join(work, 'files'),
      Backups__PgDumpPath: `${pg}/pg_dump.exe`,
      Jwt__SigningKey: secret(48),
      DataProtection__KeyEncryptionKey: secret(32),
      Admin__Email: 'superadmin@e2e.example.com',
      Admin__Password: `Zx-${randomBytes(12).toString('hex')}7`,
      Database__MigrateOnStartup: 'true',
      Database__SeedOnStartup: 'true',
      Database__SeedDemoData: 'true',
      Proxy__TrustForwardedHeaders: 'true',
      Payments__Provider: 'Fake',
      Payments__ApiBaseUrl: origin,
      Payments__WebBaseUrl: origin,
      Auth__WebBaseUrl: origin,
      Cors__Origins__0: origin,
      // As in docker-compose.e2e.yml: dozens of accounts from one address; the limits stay on and are checked.
      Auth__AuthPermitPerMinute: '600',
      RateLimits__GlobalPerMinute: '100000',
      RateLimits__BookingPerMinute: '10000',
    },
  });
  await ready(`http://localhost:${API_PORT}/health/ready`, api);
  web = await serve(existsSync(path.join(dist, 'browser')) ? path.join(dist, 'browser') : dist);

  console.log('4/4 Playwright');
  const suite = spawn(process.execPath, [path.join(E2E, 'node_modules/@playwright/test/cli.js'), 'test', ...process.argv.slice(2)], {
    cwd: E2E,
    stdio: 'inherit',
    env: { ...process.env, E2E_BASE_URL: origin, E2E_LOCAL: '1', E2E_PSQL: `${pg}/psql.exe`, E2E_PG_PORT: String(PG_PORT) },
  });
  code = await new Promise((resolve) => suite.on('exit', (status) => resolve(status ?? 1)));
} catch (error) {
  console.error(error.message);
} finally {
  web?.closeAllConnections();
  web?.close();
  if (code !== 0 && existsSync(path.join(work, 'api.log'))) {
    writeFileSync(path.join(E2E, 'test-results-api.log'), readFileSync(path.join(work, 'api.log')));
    console.log('The log of the API is in e2e/test-results-api.log');
  }
  if (api && api.exitCode === null) {
    api.kill();
    await new Promise((resolve) => api.once('exit', resolve));
  }
  if (pgStarted) {
    spawnSync(`${pg}/pg_ctl.exe`, ['-D', data, '-m', 'immediate', '-w', 'stop'], { stdio: 'ignore' });
  }
  rmSync(work, { recursive: true, force: true, maxRetries: 10, retryDelay: 500 });
}
process.exit(code);
