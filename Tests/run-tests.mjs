// Runs the lobby, web server and router code against a pretend railroad and a pretend router.
// Usage: node Tests/run-tests.mjs <path to PretendGame.dll> <path to dotnet> [path to a Chromium browser]
import { spawn } from 'node:child_process';
import { createInterface } from 'node:readline';
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

const [dll, dotnet, browserPath, pictureFolder] = process.argv.slice(2);
const port = 17245;
const base = `http://localhost:${port}`;
let passed = 0, failed = 0;
function check(name, ok, extra = '') {
	if (ok) passed++; else { failed++; console.log(`FAIL ${name} ${extra}`); }
}
const sleep = ms => new Promise(r => setTimeout(r, ms));
async function until(test, ms = 8000) {
	const end = Date.now() + ms;
	for (;;) {
		try { const v = await test(); if (v) return v; } catch { }
		if (Date.now() > end) return false;
		await sleep(60);
	}
}

const game = spawn(dotnet, [dll, String(port)], { stdio: ['pipe', 'pipe', 'pipe'] });
const gameLog = [];
createInterface({ input: game.stderr }).on('line', l => gameLog.push(l));
const answers = [], takers = [];
createInterface({ input: game.stdout }).on('line', l => (takers.length ? takers.shift()(JSON.parse(l)) : answers.push(JSON.parse(l))));
const nextAnswer = () => answers.length ? Promise.resolve(answers.shift()) : new Promise(r => takers.push(r));
const tell = command => { game.stdin.write(command + '\n'); return nextAnswer(); };

class Person {
	cookie = '';
	async ask(path, { method = 'GET', body, header = true, headers = {} } = {}) {
		const h = { ...headers };
		if (this.cookie) h.Cookie = this.cookie;
		if (method === 'POST' && header) h['X-Open-Dispatcher'] = '1';
		if (body !== undefined) h['Content-Type'] = 'application/json';
		const resp = await fetch(base + path, { method, headers: h, redirect: 'manual', body: body === undefined ? (method === 'POST' ? '' : undefined) : typeof body === 'string' ? body : JSON.stringify(body) });
		const set = resp.headers.get('set-cookie');
		if (set) { this.cookie = set.split(';')[0]; this.setCookie = set; }
		const text = await resp.text();
		let json; try { json = JSON.parse(text); } catch { }
		return { status: resp.status, text, json, headers: resp.headers };
	}
	join(code, name) { return this.ask('/api/join', { method: 'POST', body: { code, name } }); }
	post(path) { return this.ask(path, { method: 'POST' }); }
}

try {
	await nextAnswer();

	// ---- before hosting: nothing leaks
	const stranger = new Person();
	const secret = ['/track', '/station', '/junction', '/player', '/updates/abc', '/api/invite', '/car', '/car/g1', '/signals'];
	for (const path of secret) check(`closed: ${path} is refused`, (await stranger.ask(path)).status === 401);
	for (const path of ['/junction/0/toggle', '/api/people/1/dispatcher', '/car/g1/control?throttle=1', '/api/leave', '/api/room/open', '/api/room/close'])
		check(`closed: POST ${path} is refused`, (await stranger.post(path)).status === 401);
	check('front page is the lobby', (await stranger.ask('/')).text.includes('join.js'));
	check('old blank password trick is refused', (await stranger.ask('/track', { headers: { Authorization: 'Basic ' + btoa('a:') } })).status === 401);
	check('joining a closed room', (await stranger.join('AAAA-AAAA', 'Zed')).json.error === 'Closed');
	check('unknown file', (await stranger.ask('/res/nothing.js')).status === 404);
	for (const path of ['/res/..%2f..%2finfo.json', '/res/%2e%2e/info.json', '/res/..%5cinfo.json'])
		check('no climbing out of the folder', (await stranger.ask(path)).status >= 400);
	check('PUT is refused', (await stranger.ask('/', { method: 'PUT' })).status === 405);
	const page = await stranger.ask('/join/ABCD-EFGH');
	check('invite page has a content policy', page.headers.get('content-security-policy')?.includes("default-src 'none'"));
	check('invite page is not stored', page.headers.get('cache-control') === 'no-store');

	// ---- host key
	const { ticket } = await tell('ticket');
	check('wrong host key', (await new Person().ask('/host/' + 'a'.repeat(64))).headers.get('set-cookie') === null);
	const host = new Person();
	check('host key signs in', (await host.ask('/host/' + ticket)).status === 302 && host.cookie !== '');
	check('cookie is locked down', /HttpOnly/.test(host.setCookie) && /SameSite=Strict/.test(host.setCookie));
	const again = new Person();
	await again.ask('/host/' + ticket);
	check('host key works only once', again.cookie === '');
	const icon = (await tell('icon')).ticket;
	check('web icon key stays until used', (await tell('icon')).ticket === icon && icon !== ticket);
	const viaIcon = new Person();
	await viaIcon.ask('/host/' + icon);
	check('web icon opens the map', (await viaIcon.ask('/')).text.includes('main.js'));
	const copied = new Person();
	await copied.ask('/host/' + icon);
	check('used web icon key is dead', copied.cookie === '' && (await tell('icon')).ticket !== icon);
	check('host sees the map page', (await host.ask('/')).text.includes('main.js'));
	check('host gets tracks', Object.keys((await host.ask('/track')).json).length === 9);
	check('host gets the stations', (await host.ask('/station')).json.some(s => s.id === 'SM' && s.name === 'Steel Mill' && s.position.length === 2));
	check('no invite while closed', (await host.ask('/api/invite')).json.link === null);

	// ---- opening the room
	let state = await tell('open');
	check('room code looks right', /^[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}$/.test(state.code), state.code);
	const code = state.code;
	check('invite link', (await host.ask('/api/invite')).json.link.endsWith('/join/' + code));
	const guest = new Person();
	check('wrong code', (await guest.join('AAAA-AAAA', 'Guest')).json.error === 'WrongCode');
	check('empty name', (await guest.join(code, ' <> ')).json.error === 'BadName');
	check('join without the header is refused', (await guest.ask('/api/join', { method: 'POST', header: false, body: { code, name: 'Guest' } })).status === 403);
	check('broken join text', (await guest.ask('/api/join', { method: 'POST', body: '{oops' })).status === 400);
	check('huge join text', (await guest.ask('/api/join', { method: 'POST', body: 'x'.repeat(5000) })).status === 400);
	const asked = await guest.join(code.toLowerCase().replace('-', ' '), 'Guest<b>');
	check('asking to join, code typed loosely, name cleaned', asked.json.state === 'waiting' && asked.json.name === 'Guestb', asked.text);
	check('asking twice keeps the place', (await guest.join(code, 'Other')).json.name === 'Guestb');
	for (const path of secret) check(`waiting: ${path} is refused`, (await guest.ask(path)).status === 401);
	check('waiting: switch is refused', (await guest.post('/junction/0/toggle')).status === 401);
	check('waiting: front page is still the lobby', (await guest.ask('/')).text.includes('join.js'));

	const first = (await host.ask('/updates/h1')).json;
	check('host gets everything at first', ['people', 'cars', 'jobs', 'junctions', 'player'].every(t => t in first));
	check('host sees who waits', first.people.waiting.length === 1 && first.people.waiting[0].name === 'Guestb');
	check('no tokens in the people list', !JSON.stringify(first.people).includes(guest.cookie.split('=')[1]));
	const id = first.people.waiting[0].id;

	// ---- viewer, then dispatcher
	check('guest cannot let themselves in', (await guest.post(`/api/people/${id}/dispatcher`)).status === 401);
	check('host lets in as viewer', (await host.post(`/api/people/${id}/viewer`)).status === 204);
	check('page learns it is in', (await guest.ask('/api/me')).json.state === 'in');
	check('viewer gets the map page', (await guest.ask('/')).text.includes('main.js'));
	check('viewer gets tracks', (await guest.ask('/track')).status === 200);
	check('viewer cannot throw switches', (await guest.post('/junction/0/toggle')).status === 403);
	check('viewer cannot promote', (await guest.post(`/api/people/${id}/dispatcher`)).status === 403);
	check('viewer cannot run the room', (await guest.post('/api/room/close')).status === 403 && (await guest.post('/api/room/new-code')).status === 403 && (await tell('')).open);
	check('viewer cannot get the invite', (await guest.ask('/api/invite')).status === 404);
	const seen = (await guest.ask('/updates/g1')).json;
	check('viewer sees people but not who waits', seen.people.people.length === 2 && !('waiting' in seen.people) && !('code' in seen.people) && !('router' in seen.people) && seen.people.you.role === 'viewer');
	const news = guest.ask('/updates/g1');
	await sleep(150);
	await host.post(`/api/people/${id}/dispatcher`);
	const told = (await news).json;
	check('role change arrives at once', told.people?.you.role === 'dispatcher', JSON.stringify(told));
	const before = (await tell('')).switches[0];
	check('dispatcher throws a switch', (await guest.post('/junction/0/toggle')).json === 1 - before);
	check('the switch really moved', (await tell('')).switches[0] === 1 - before);
	check('host page hears about the switch', await until(async () => 'junctions' in (await host.ask('/updates/h1')).json));
	check('switch without the header is refused', (await guest.ask('/junction/0/toggle', { method: 'POST', header: false })).status === 403);
	check('GET does not throw a switch', (await guest.ask('/junction/0/toggle')).status === 404);
	check('switch that is not there', (await guest.post('/junction/99/toggle')).status === 404 && (await guest.post('/junction/-1/toggle')).status === 404);
	check('driving is gone', (await guest.post('/car/g1/control?throttle=1')).status === 404 && (await host.post('/car/g1/control?throttle=1')).status === 404);
	check('host cannot be removed', (await host.post('/api/people/0/send-away')).status === 404);
	await tell('tag broken');
	await tell('tag player');
	check('one broken part does not stop the rest', await until(async () => 'player' in ((await guest.ask('/updates/g1')).json ?? {})));

	// ---- same names, being turned away, removed, leaving
	const twin = new Person();
	check('same name gets a number', (await twin.join(code, 'guestb')).json.name === 'guestb 2');
	const twinId = (await until(async () => (await host.ask('/updates/h2')).json.people?.waiting?.[0]?.id));
	check('host turns someone away', (await host.post(`/api/people/${twinId}/send-away`)).status === 204);
	check('they are told', (await twin.ask('/api/me')).json.state === 'turned-away');
	check('and get nothing', (await twin.ask('/track')).status === 401);
	await until(async () => Object.keys((await Promise.race([guest.ask('/updates/g1'), sleep(400).then(() => ({ json: {} }))])).json).length === 0);
	const held = guest.ask('/updates/g9').then(() => guest.ask('/updates/g9'));
	await sleep(250);
	const start = Date.now();
	await host.post(`/api/people/${id}/send-away`);
	check('removed person is cut off at once', (await held).status === 401 && Date.now() - start < 1500);
	check('removed person is told', (await guest.ask('/api/me')).json.state === 'removed');
	check('removed person cannot throw switches', (await guest.post('/junction/0/toggle')).status === 401);
	check('removed person can ask again, but waits', (await guest.join(code, 'Guest')).json.state === 'waiting');
	check('leaving the queue needs to be inside', (await guest.post('/api/leave')).status === 401);

	// ---- too many tries, new code, closing
	const pest = new Person();
	let last;
	for (let i = 0; i < 12; i++) last = await pest.join('BBBB-BBBB', 'Pest');
	check('guessing codes is stopped', last.json.error === 'TooManyTries');
	check('even with the right code', (await pest.join(code, 'Pest')).json.error === 'TooManyTries');
	const waitingId = (await until(async () => (await host.ask('/updates/h3')).json.people?.waiting?.[0]?.id));
	await host.post(`/api/people/${waitingId}/dispatcher`);
	state = await tell('code');
	check('new code is different', state.code !== code);
	check('people inside stay after a new code', (await guest.ask('/track')).status === 200);
	check('leaving works', (await guest.post('/api/leave')).status === 204 && (await guest.ask('/track')).status === 401 && (await guest.ask('/api/me')).json.state === 'none');
	await tell('close'); state = await tell('open');
	check('tries are forgotten when a room reopens', (await pest.join(state.code, 'Pest')).json.state === 'waiting');
	const crowd = [];
	for (let i = 0; i < 3; i++) crowd.push((await new Person().join(state.code, 'Crowd')).json);
	check('three waiting per address at most', crowd.filter(c => c.state === 'waiting').length === 2 && crowd.at(-1).error === 'Busy', JSON.stringify(crowd));
	await tell('close');
	check('closing sends everyone away', (await pest.ask('/api/me')).json.state === 'none' && (await host.ask('/track')).status === 200);
	await tell('reset');
	check('reset signs the web icon browser out too', (await viaIcon.ask('/track')).status === 401);
	check('reset signs the host out too', (await host.ask('/track')).status === 401);

	// ---- cars Persistent Jobs has put away
	check('far cars: none without Persistent Jobs', (await tell('far-cars missing')).read.length === 0);
	const far = (await tell('far-cars some')).read;
	check('far cars: good ones are read, broken ones are skipped', far.map(c => c.id).join() === 'FAR001,FAR002', JSON.stringify(far));
	check('far cars: place, turn and length', far[0].x === 7815 && far[0].z === 7790 && far[0].rotation === 90 && far[0].length === 17.5, JSON.stringify(far[0]));
	check('far cars: unknown length gets the usual one', far[1].length === 14);
	check('far cars: a changed Persistent Jobs does no harm', (await tell('far-cars changed')).read.length === 0);
	check('far cars: gone once they are back', (await tell('far-cars none')).read.length === 0);

	// ---- public address and port check; the router is only ever asked for its address
	const real = await tell('real-check');
	check('own page check only accepts this game', real.works && !real.wrong && !real.nobody, JSON.stringify(real));
	check('own page check needs the key', (await stranger.ask('/check/abc')).status === 404);
	const settled = () => until(async () => { const s = await tell(''); return s.port !== 'Checking' && s; });
	for (const [mode, typed, expected, words, address] of [
		['normal', '', 'Works', 'friends can join', '203.0.113.5'],
		['blocked', '', 'Unsure', `forward TCP port ${port}`, '203.0.113.5'],
		['shared', '', 'NoAddress', 'directly on the internet', null],
		['none', '', 'NoAddress', 'Type it under settings', null],
		['none', ' typed.example', 'Works', 'friends can join', 'typed.example'],
		['none', ' other.example', 'Unsure', 'forward TCP port', 'other.example'],
	]) {
		await tell('router-mode ' + mode);
		await tell('port-check' + typed);
		state = await settled();
		check(`port check: ${mode}${typed}`, state.port === expected && state.portMessage.includes(words) && state.address === address, JSON.stringify(state));
		check(`port check: ${mode}${typed} only asks the address`, state.calls.every(c => c === 'GetExternalIPAddress') && !(typed && state.calls.length), JSON.stringify(state.calls));
		state = await tell('port-stop');
		check(`port check: ${mode}${typed} stops`, state.port === 'Off' && state.address === null && state.portMessage === '');
	}
	await tell('router-mode normal');
	await tell('port-check'); await tell('port-stop');
	await sleep(500);
	check('a late answer after stopping is ignored', (await tell('')).port === 'Off');
	if (browserPath) await browserTests();
} catch (e) {
	failed++;
	console.log('FAIL test script stopped:', e.stack);
} finally {
	game.stdin.write('quit\n');
	setTimeout(() => game.kill(), 2000).unref();
}
console.log(`${passed + failed} checks, ${passed} passed, ${failed} failed`);
if (failed) console.log('--- game log\n' + gameLog.slice(-15).join('\n'));
process.exit(failed ? 1 : 0);

// ---- the real pages in a real browser
async function browserTests() {
	const profile = mkdtempSync(join(tmpdir(), 'od-test-'));
	const browser = spawn(browserPath, ['--headless=new', '--remote-debugging-port=0', `--user-data-dir=${profile}`,
		'--no-first-run', '--no-default-browser-check', '--disable-extensions', '--disable-background-networking', '--window-size=1280,800', 'about:blank'], { stdio: ['ignore', 'ignore', 'pipe'] });
	let closeBrowser = () => { };
	try {
		const address = await new Promise((resolve, reject) => {
			createInterface({ input: browser.stderr }).on('line', l => { const m = l.match(/listening on (ws:\S+)/); if (m) resolve(m[1]); });
			// some browsers hand over to a second process, and then only this file says where they listen
			const portFile = join(profile, 'DevToolsActivePort');
			const look = setInterval(() => { try { const [p, path] = readFileSync(portFile, 'utf8').trim().split('\n'); if (path) { clearInterval(look); resolve(`ws://127.0.0.1:${p}${path.trim()}`); } } catch { } }, 200);
			setTimeout(() => { clearInterval(look); reject(new Error('browser did not start')); }, 20000).unref();
		});
		const socket = new WebSocket(address);
		await new Promise(r => socket.addEventListener('open', r));
		let nextId = 1; const pending = new Map(); const problems = [];
		socket.addEventListener('message', m => {
			const msg = JSON.parse(m.data);
			if (msg.id) { const p = pending.get(msg.id); pending.delete(msg.id); msg.error ? p.reject(new Error(msg.error.message)) : p.resolve(msg.result); }
			else if (msg.method === 'Runtime.exceptionThrown') problems.push(msg.params.exceptionDetails.exception?.description ?? msg.params.exceptionDetails.text);
			else if (msg.method === 'Log.entryAdded' && msg.params.entry.level === 'error') problems.push(`${msg.params.entry.text} ${msg.params.entry.url ?? ''}`);
		});
		const send = (method, params = {}, sessionId) => new Promise((resolve, reject) => {
			const id = nextId++; pending.set(id, { resolve, reject });
			socket.send(JSON.stringify({ id, method, params, sessionId }));
		});
		closeBrowser = () => Promise.race([send('Browser.close'), sleep(2000)]).catch(() => { });
		async function newPage(url, width = 1280) {
			// each person gets their own cookies
			const { browserContextId } = await send('Target.createBrowserContext');
			const { targetId } = await send('Target.createTarget', { url: 'about:blank', browserContextId });
			const { sessionId } = await send('Target.attachToTarget', { targetId, flatten: true });
			for (const d of ['Runtime', 'Log', 'Page']) await send(d + '.enable', {}, sessionId);
			await send('Emulation.setDeviceMetricsOverride', { width, height: 800, deviceScaleFactor: 1, mobile: false }, sessionId);
			await send('Page.navigate', { url }, sessionId);
			const run = async code => (await send('Runtime.evaluate', { expression: code, awaitPromise: true, returnByValue: true }, sessionId)).result.value;
			return {
				run,
				has: (text, ms) => until(() => run(`document.body.innerText.includes(${JSON.stringify(text)})`), ms),
				click: text => run(`(()=>{const b=[...document.querySelectorAll('button')].find(b=>b.textContent===${JSON.stringify(text)}&&b.offsetParent);if(!b)return false;b.click();return true})()`),
				picture: async name => { if (pictureFolder) writeFileSync(join(pictureFolder, name + '.png'), Buffer.from((await send('Page.captureScreenshot', { format: 'png' }, sessionId)).data, 'base64')); },
			};
		}

		await tell('reset');
		const driver = await newPage(`${base}/host/${(await tell('ticket')).ticket}?lobby`);
		check('browser: lobby link opens the lobby panel', await until(() => driver.run('!!document.querySelector("#peopleTab.active") && !document.querySelector("#sidebar.collapsed") && location.hash === ""')));
		check('browser: driver opens the room from the page', await driver.has('Only you can see the map') && await driver.click('Open to friends') && await until(async () => (await tell('')).open));
		check('browser: driver sees the room code', await driver.has((await tell('')).code));
		await sleep(700);
		await driver.click('Check my port');
		check('browser: Check my port shows the answer', await driver.has('I checked your port'));
		await driver.picture('0-driver-lobby');
		await driver.click('Lobby');
		check('browser: Lobby button closes the panel', await until(() => driver.run('!!document.querySelector("#sidebar.collapsed")')));
		const oldCode = (await tell('')).code;
		await driver.run('document.getElementById("newCode").click()');
		check('browser: new room code', await until(async () => (await tell('')).code !== oldCode));
		const room = await tell('');
		check('browser: driver map loads', await until(() => driver.run('document.querySelectorAll("#map svg[id^=J-]").length === 3 && !!document.getElementById("L-001")')));
		await until(() => driver.run('myRole === "host"'));
		const box = id => `(r => [r.left, r.top, r.right, r.bottom])(document.getElementById('station-${id}').getBoundingClientRect())`;
		await driver.run('map.setView([0.071, 0.075], 13, { animate: false }); 0');
		await sleep(700);
		check('browser: station names are on the map', await until(() => driver.run('document.getElementById("station-SM")?.innerText.replace(/\\s+/g, " ") === "SM Steel Mill" && document.getElementById("station-SM").offsetWidth > 0')));
		const [a, b] = [await driver.run(box('HB')), await driver.run(box('HMB'))];
		check('browser: neighbors do not cover each other', a[3] <= b[1] || b[3] <= a[1] || a[2] <= b[0] || b[2] <= a[0], JSON.stringify([a, b]));
		check('browser: station names cannot carry code', await driver.run('document.querySelectorAll("img[src=y]").length') === 0);
		await driver.picture('8-station-names');
		await driver.run('document.getElementById("stationNameCheckbox").click()');
		check('browser: station names can be turned off', await driver.run('document.getElementById("station-SM").offsetWidth') === 0);
		await driver.run('document.getElementById("stationNameCheckbox").click()');
		check('browser: search finds a station', await driver.run('searchAll("steel")[0]?.label') === '[S] Steel Mill (SM)');
		await driver.run('map.setView([0.071, 0.0715], 19, { animate: false }); 0');
		check('browser: names step aside up close', await until(() => driver.run('document.getElementById("station-HB").offsetWidth === 0')));
		await tell('far-cars some');
		check('browser: far cars are on the map', await until(() => driver.run('!!document.getElementById("FAR001") && !!document.getElementById("FAR002") && !!document.getElementById("carList-FAR001")')));
		check('browser: far cars have a dashed edge, others do not', await driver.run('!!document.querySelector("#FAR001 rect[stroke-dasharray]") && !document.querySelector("#BOX123 rect[stroke-dasharray]")'));
		check('browser: far cars show their job', await until(() => driver.run('document.getElementById("carList-FAR001").textContent.includes("HB-FH-11")')));
		await driver.run('sidebar.open("jobsTab"); map.fitBounds([[0.0699, 0.0701], [0.0703, 0.0708]]); 0');
		await sleep(900);
		await driver.picture('7-far-cars-and-colors');
		await driver.run('sidebar.open("peopleTab"); sidebar.close(); 0');
		await tell('far-cars none');
		check('browser: far cars leave the map when put back', await until(() => driver.run('!document.getElementById("FAR001") && !!document.getElementById("BOX123")')));
		const friend = await newPage(`${base}/join/${room.code}`, 420);
		check('browser: lobby shows', await friend.has('Join the map'));
		check('browser: link fills the code', await friend.run('document.getElementById("codeRow").hidden && document.getElementById("code").value') === room.code);
		await friend.picture('1-lobby');
		await friend.run('document.getElementById("name").value="Friend"; document.getElementById("send").click()');
		check('browser: friend waits', await friend.has('Waiting for the driver'));
		await friend.picture('2-waiting');
		check('browser: driver is told', await driver.has('Friend wants to join'));
		await driver.picture('3-driver-asked');
		check('browser: Lobby button counts who waits', await driver.has('Lobby (1 waiting)'));
		check('browser: driver clicks Viewer', await driver.click('Viewer'));
		check('browser: friend lands on the map', await until(() => friend.run('location.pathname === "/" && document.querySelectorAll("#map svg[id^=J-]").length === 3')));
		await until(() => friend.run('updatePeople.started'));
		const clickSwitch = page => page.run('document.getElementById("J-1").dispatchEvent(new MouseEvent("click",{bubbles:true}))');
		const was = (await tell('')).switches[1];
		await clickSwitch(friend);
		check('browser: viewer is told why not', await friend.has('You are a viewer') && (await tell('')).switches[1] === was);
		check('browser: Lobby button opens the panel', await driver.click('Lobby') && await until(() => driver.run('!document.querySelector("#sidebar.collapsed") && !!document.querySelector("#peopleTab.active")')));
		await sleep(700);
		await driver.picture('4-driver-people');
		check('browser: driver makes them dispatcher', await driver.click('Make dispatcher'));
		check('browser: friend is told', await friend.has('You are now a dispatcher'));
		const look = await driver.run('document.getElementById("J-1").innerHTML');
		await clickSwitch(friend);
		check('browser: friend throws a switch', await until(async () => (await tell('')).switches[1] === 1 - was));
		check('browser: driver sees it move', await until(async () => (await driver.run('document.getElementById("J-1").innerHTML')) !== look));
		await tell('name <img src=x onerror=alert(1)>');
		await friend.run('sidebar.open("jobsTab"); 0');
		check('browser: jobs list', await friend.has('HB-FH-01'));
		check('browser: names cannot carry code', await friend.run('document.querySelectorAll("img[src=x]").length') === 0);
		await friend.run('sidebar.open("peopleTab"); 0');
		await sleep(700);
		await friend.picture('5-friend-phone');
		check('browser: nothing went wrong so far', problems.filter(p => !/403/.test(p)).length === 0, problems.join(' | '));

		await tell('server-off');
		check('browser: lost connection is shown', await friend.has('Lost the connection'));
		await tell('restart');
		check('browser: connection comes back', await until(() => friend.run('document.getElementById("connection").hidden'), 10000));
		await driver.click('Remove');
		check('browser: removed friend is told', await friend.has('The driver removed you from the map', 25000));
		await friend.picture('6-removed');
		await friend.run('document.getElementById("send").click()');
		check('browser: name must be typed again', !(await friend.run('document.getElementById("form").hidden')));
		await friend.run('document.getElementById("name").value="Friend"; document.getElementById("code").value="' + room.code + '"; document.getElementById("send").click()');
		check('browser: can ask again', await friend.has('Waiting for the driver'));
		await driver.click('Stop hosting');
		check('browser: driver stops hosting from the page', await until(async () => !(await tell('')).open));
		check('browser: closing the room is explained', await friend.has('stopped hosting'));
	} finally {
		await closeBrowser();
		browser.kill();
		await sleep(800);
		try { rmSync(profile, { recursive: true, force: true, maxRetries: 5, retryDelay: 300 }); } catch { console.log('left behind: ' + profile); }
	}
}
