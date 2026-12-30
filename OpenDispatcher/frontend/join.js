const el = id => document.getElementById(id);
const linkCode = location.pathname.startsWith('/join/') ? location.pathname.slice(6).replace(/[^A-Za-z0-9-]/g, '') : '';
let wasWaiting = false;

const joinErrors = {
	Closed: 'The driver isn\'t hosting right now. Ask them to open the room, then try again.',
	WrongCode: 'That room code isn\'t right. Ask the driver for a new invite.',
	BadName: 'Please type a name with letters or numbers.',
	Busy: 'The room is full right now. Try again in a few minutes.',
	TooManyTries: 'Too many tries. Wait a minute, then try again.',
};

function show(title, text, withForm) {
	el('title').textContent = title;
	el('text').textContent = text;
	el('form').hidden = !withForm;
}

function showForm(title, text) {
	show(title, text, true);
	el('codeRow').hidden = linkCode !== '' && el('error').textContent !== joinErrors.WrongCode;
	if (!el('code').value) el('code').value = linkCode;
}

function apply(me) {
	if (me.state === 'in') {
		location.replace('/');
		return;
	}
	if (me.state === 'waiting') {
		wasWaiting = true;
		show(`Hi ${me.name}`, 'Waiting for the driver to let you in. Keep this page open.', false);
		setTimeout(check, 2000);
		return;
	}
	if (me.state === 'turned-away') {
		showForm('Not this time', 'The driver didn\'t let you in. You can ask again if you think that was a mistake.');
	} else if (me.state === 'removed') {
		showForm('You were removed', 'The driver removed you from the map. You can ask to join again.');
	} else if (!me.open) {
		showForm('Open Dispatcher', wasWaiting
			? 'The driver stopped hosting.'
			: 'The driver isn\'t hosting right now. Open the room first, then try again.');
	} else if (wasWaiting) {
		showForm('You lost your place', 'Your request ran out. Please ask again.');
	} else {
		showForm('Join the map', 'Throw the switches while your friend drives.');
	}
	wasWaiting = false;
}

function check() {
	return fetch('/api/me')
		.then(resp => resp.json())
		.then(apply)
		.catch(() => {
			show('No connection', 'The game isn\'t answering. Trying again…', false);
			setTimeout(check, 3000);
		});
}

el('form').addEventListener('submit', e => {
	e.preventDefault();
	el('error').textContent = '';
	el('send').disabled = true;
	fetch('/api/join', {
		method: 'POST',
		headers: { 'Content-Type': 'application/json', 'X-Open-Dispatcher': '1' },
		body: JSON.stringify({ name: el('name').value, code: el('code').value }),
	})
		.then(resp => {
			if (!resp.ok) throw new Error(`HTTP ${resp.status}`);
			return resp.json();
		})
		.then(answer => {
			if (answer.error) {
				el('error').textContent = joinErrors[answer.error] || 'That didn\'t work. Try again.';
				if (answer.error === 'WrongCode') el('codeRow').hidden = false;
			} else {
				apply(answer);
			}
		})
		.catch(() => { el('error').textContent = 'The game didn\'t answer. Try again.'; })
		.then(() => { el('send').disabled = false; });
});

check();
