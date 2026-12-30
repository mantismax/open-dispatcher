// Who is on the map, and the host's buttons for letting people in.

const roleNames = { host: 'driver', dispatcher: 'dispatcher', viewer: 'viewer' };
let myRole = 'viewer';
let toastTimeoutId;
let othersInside = 0;

function toast(text) {
	const box = document.getElementById('toast');
	box.textContent = text;
	box.hidden = false;
	clearTimeout(toastTimeoutId);
	toastTimeoutId = setTimeout(() => { box.hidden = true; }, 4000);
}

function post(path) {
	return fetch(path, { method: 'POST', headers: { 'X-Open-Dispatcher': '1' } });
}

function personButton(text, person, action) {
	const button = document.createElement('button');
	button.type = 'button';
	button.textContent = text;
	button.addEventListener('click', () => {
		button.disabled = true;
		post(`/api/people/${person.id}/${action}`)
			.then(resp => { if (!resp.ok) toast(`That didn't work for ${person.name}.`); })
			.catch(() => toast('The game didn\'t answer.'))
			.then(() => { button.disabled = false; });
	});
	return button;
}

function updatePeople(data) {
	const previousRole = myRole;
	myRole = data.you.role;
	document.body.dataset.role = myRole;
	document.getElementById('myRole').textContent = {
		host: 'You are the driver.',
		dispatcher: 'You are a dispatcher. Click a switch to throw it.',
		viewer: 'You are a viewer. You can look around, but not throw switches.',
	}[myRole];
	if (updatePeople.started && previousRole !== myRole)
		toast(`You are now a ${roleNames[myRole]}.`);
	updatePeople.started = true;

	document.getElementById('peopleList').replaceChildren(...data.people.map(person => {
		const item = document.createElement('li');
		const name = document.createElement('span');
		name.textContent = `${person.name}${person.you ? ' (you)' : ''}`;
		const role = document.createElement('small');
		role.textContent = roleNames[person.role] + (person.online ? '' : ', page closed');
		item.append(name, role);
		if (myRole === 'host' && person.role !== 'host') {
			const buttons = document.createElement('div');
			buttons.append(
				person.role === 'viewer'
					? personButton('Make dispatcher', person, 'dispatcher')
					: personButton('Make viewer', person, 'viewer'),
				personButton('Remove', person, 'send-away'));
			item.append(buttons);
		}
		return item;
	}));

	document.getElementById('waiting').replaceChildren(...(data.waiting || []).map(person => {
		const box = document.createElement('div');
		const text = document.createElement('strong');
		text.textContent = `${person.name} wants to join`;
		box.append(text,
			personButton('Dispatcher', person, 'dispatcher'),
			personButton('Viewer', person, 'viewer'),
			personButton('Turn away', person, 'send-away'));
		return box;
	}));

	const waiting = (data.waiting || []).length;
	document.getElementById('lobbyButton').textContent = waiting ? `Lobby (${waiting} waiting)` : 'Lobby';
	document.getElementById('room').hidden = myRole !== 'host';
	document.getElementById('roomText').textContent = data.open
		? `Room code: ${data.code}. ${data.router || ''}`
		: 'Only you can see the map right now.';
	document.getElementById('openRoom').hidden = !!data.open;
	for (const id of ['copyInvite', 'checkPort', 'newCode', 'closeRoom'])
		document.getElementById(id).hidden = !data.open;
	othersInside = data.people.length - 1;
	document.getElementById('leave').hidden = myRole === 'host';
}

document.getElementById('copyInvite').addEventListener('click', () => {
	fetch('/api/invite')
		.then(resp => resp.json())
		.then(({ link }) => link
			? navigator.clipboard.writeText(link).then(() => toast('Invite copied. It contains your internet address, so send it only to friends.'))
			: toast('I don\'t know your public address yet. Look in the mod menu in the game.'))
		.catch(() => toast('Couldn\'t copy. Use "Copy invite" in the game.'));
});

function roomButton(id, action, done) {
	document.getElementById(id).addEventListener('click', () => {
		if (action === 'close' && othersInside > 0 && !confirm('Stop hosting? Everyone else will be sent away.')) return;
		post(`/api/room/${action}`)
			.then(resp => toast(resp.ok ? done : 'That didn\'t work. Try again.'))
			.catch(() => toast('The game didn\'t answer.'));
	});
}
roomButton('openRoom', 'open', 'The room is open. Copy the invite and send it to a friend.');
roomButton('checkPort', 'check', 'Checking your port…');
roomButton('newCode', 'new-code', 'Old invites no longer work. People inside can stay.');
roomButton('closeRoom', 'close', 'You stopped hosting.');

document.getElementById('leave').addEventListener('click', () => {
	post('/api/leave').then(() => location.replace('/')).catch(() => toast('The game didn\'t answer.'));
});
