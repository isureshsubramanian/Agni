'use strict';
const byId = id => document.getElementById(id);
const notice = byId('notice');
const error = byId('error');
const content = byId('content');
const invitation = byId('invitation');
const dialog = byId('confirm');
const second = byId('second');
const pause = byId('sign-in-pause');
let retryTimer;
const supported = window.isSecureContext && navigator.credentials &&
  typeof window.PublicKeyCredential?.parseCreationOptionsFromJSON === 'function' &&
  typeof PublicKeyCredential.parseRequestOptionsFromJSON === 'function' &&
  typeof PublicKeyCredential.prototype.toJSON === 'function';

class SignInPause extends Error {
  constructor(header) {
    super();
    const maxTimeoutMilliseconds = 2 ** 31 - 1;
    const seconds = /^[1-9][0-9]*$/.test(header) ? Number(header) : 0;
    this.seconds = seconds * 1000 <= maxTimeoutMilliseconds ? seconds : 0;
  }
}

function showPause(seconds) {
  clearTimeout(retryTimer);
  notice.textContent = '';
  byId('welcome').hidden = false;
  content.inert = false;
  pause.hidden = false;
  pause.textContent = seconds
    ? 'Sign-in is paused. Try again in ' + seconds + (seconds === 1 ? ' second.' : ' seconds.')
    : 'Sign-in is paused. Please try again later.';
  pause.focus();
  if (seconds) {
    byId('sign-in').disabled = true;
    retryTimer = setTimeout(() => {
      retryTimer = undefined;
      byId('sign-in').disabled = !supported;
      pause.textContent = 'You can try signing in again.';
    }, seconds * 1000);
  }
}

async function post(operation, data = {}, expectJson = false) {
  const response = await fetch('/agni-account/' + operation, {
    method: 'POST',
    mode: 'same-origin',
    credentials: 'same-origin',
    referrerPolicy: 'same-origin',
    redirect: 'error',
    cache: 'no-store',
    signal: AbortSignal.timeout(30000),
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(data, (_, v) => typeof v === 'bigint' ? JSON.rawJSON(String(v)) : v)
  });
  if (response.status === 429 && ['options', 'sign-in', 'second'].includes(operation)) {
    throw new SignInPause(response.headers.get('Retry-After'));
  }
  if (response.status === 200 && (operation === 'sign-in' || operation === 'enroll')) {
    const options = await response.json();
    if (typeof options?.challenge !== 'string' || !options.challenge) throw new Error();
    return { enrolling: operation === 'enroll', options };
  }
  if (response.status !== (expectJson ? 200 : 204)) throw new Error();
  if (!expectJson) return;
  if (operation !== 'status') return response.json();
  return JSON.parse(await response.text(), (_, value, context) => {
    if (typeof value !== 'number' || Number.isSafeInteger(value)) return value;
    if (!context?.source || !JSON.rawJSON || !/^[1-9][0-9]{0,18}$/.test(context.source)) throw new Error();
    return BigInt(context.source);
  });
}

async function create(options) {
  const publicKey = PublicKeyCredential.parseCreationOptionsFromJSON(options);
  const credential = await navigator.credentials.create({ publicKey });
  return credential.toJSON();
}

async function verify(options) {
  const publicKey = PublicKeyCredential.parseRequestOptionsFromJSON(options);
  const credential = await navigator.credentials.get({ publicKey });
  return credential.toJSON();
}

function showStatus(state) {
  if (typeof state?.signedIn !== 'boolean' ||
      (state.protectedAccount !== undefined && typeof state.protectedAccount !== 'boolean') ||
      !Array.isArray(state.devices) || !state.devices.every(id =>
        (Number.isSafeInteger(id) && id > 0) ||
        (typeof id === 'bigint' && id > 0n && id <= 9223372036854775807n)) ||
      !Array.isArray(state.sessions) || state.sessions.length > 10 ||
      state.sessions.filter(row => row.current === true).length !== Number(state.signedIn) ||
      !state.sessions.every(row => Number.isSafeInteger(row.started) && row.started >= 0 &&
        row.started <= 8640000000000000 && typeof row.current === 'boolean' &&
        (row.current ? row.selection == null :
          typeof row.selection === 'string' && /^[a-zA-Z0-9_-]{43}$/.test(row.selection)))) throw new Error();
  byId('invite').open = false;
  byId('account').hidden = !state.signedIn;
  byId('welcome').hidden = state.signedIn;
  byId('ordinary').hidden = byId('add').hidden = state.protectedAccount === true;
  byId('managed').hidden = !state.protectedAccount;
  byId('devices').replaceChildren();
  byId('sessions').replaceChildren();
  if (state.signedIn) {
    for (const device of state.devices) {
      const row = byId('device-row').content.cloneNode(true);
      row.querySelector('span').textContent = 'Device ' + device;
      const button = row.querySelector('button');
      if (state.protectedAccount || state.devices.length === 1) {
        button.remove();
      } else {
        button.setAttribute('aria-label', 'Remove device ' + device);
        button.addEventListener('click', () => confirmAction(device));
      }
      byId('devices').append(row);
    }
    const local = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' });
    for (const { started, current, selection } of state.sessions) {
      const row = byId('session-row').content.cloneNode(true);
      const time = row.querySelector('time');
      time.dateTime = new Date(started).toISOString();
      time.textContent = local.format(started);
      const button = row.querySelector('button');
      if (current) {
        time.textContent += ' · This browser';
        button.remove();
      } else {
        button.setAttribute('aria-label', 'Sign out session started ' + time.textContent);
        button.addEventListener('click', () => confirmAction(undefined, selection, time.textContent));
      }
      byId('sessions').append(row);
    }
  }
  byId('unsupported').hidden = !!supported;
  byId('invite').hidden = !supported;
  for (const button of document.querySelectorAll('.needs-key')) button.disabled = !supported;
  if (retryTimer !== undefined) byId('sign-in').disabled = true;
}

function clearSecond() {
  second.onclick = null;
  byId('second-step').hidden = true;
}

function askSecond({ enrolling, options }) {
  byId('welcome').hidden = true;
  byId('invite').open = false;
  byId('second-instructions').textContent = enrolling
    ? 'Create a passkey on a different device. The operator must witness setup on both devices and approve your account before you can sign in.'
    : 'Your first passkey was accepted. Use the other device approved by the operator to finish signing in.';
  second.querySelector('span').textContent = enrolling ? 'Create second passkey' : 'Use second device';
  second.onclick = enrolling
    ? () => run(async () => post('enroll-second', await create(options)),
        'Both passkeys created. Wait for the operator’s approval before signing in.',
        'Setup didn’t finish. Contact the operator before trying again.')
    : () => run(async () => post('second', await verify(options)),
        'Signed in.', 'Sign-in didn’t finish. Start again with both approved devices.');
  notice.textContent = '';
  byId('second-step').hidden = false;
  content.inert = false;
  byId('second-title').focus();
}

async function run(action, message, failure) {
  if (content.inert) return;
  content.inert = true;
  clearSecond();
  byId('retry').hidden = true;
  error.textContent = '';
  notice.textContent = action ? 'Working…' : 'Checking your sign-in…';
  let completed = false;
  try {
    const pending = action && await action();
    if (pending) {
      askSecond(pending);
      return;
    }
    completed = true;
  } catch (problem) {
    if (problem instanceof SignInPause) {
      showPause(problem.seconds);
      return;
    }
    error.textContent = failure;
  } finally {
    invitation.value = '';
  }
  try {
    const state = await post('status', {}, true);
    showStatus(state);
    notice.textContent = completed ? message : '';
    content.inert = false;
    if (action) byId(state.signedIn ? 'account-title' : 'sign-in').focus();
  } catch {
    byId('welcome').hidden = byId('account').hidden = true;
    byId('retry').hidden = false;
    content.inert = false;
    notice.textContent = '';
    error.textContent = 'We couldn’t check your sign-in. Check your connection and try again.';
    byId('retry').focus();
  }
}

function confirmAction(device, selection, started) {
  const remove = device !== undefined;
  const other = selection !== undefined;
  byId('question').textContent = remove ? 'Remove device ' + device + '?' :
    other ? 'Sign out this session?' : 'Sign out everywhere?';
  byId('consequence').textContent = remove
    ? 'This passkey will no longer work here. Use a passkey to confirm the removal.'
    : other ? 'The session started ' + started + ' will end. This browser will stay signed in.'
    : 'All sessions will end, including this one. You’ll need a passkey to sign in again.';
  byId('proceed').querySelector('use').setAttribute('href', remove ? '#trash' : '#exit');
  byId('proceed').querySelector('span').textContent = remove ? 'Remove device' : other ? 'Sign out' : 'Sign out everywhere';
  byId('proceed').onclick = () => {
    dialog.close();
    if (remove) {
      run(async () => {
        const proof = await verify(await post('fresh-options', { device }, true));
        await post('fresh', proof);
      }, 'Device removed.', 'We couldn’t remove this device. Check your passkeys and try again.');
    } else if (other) {
      run(() => post('end-other', { selection }), 'Session ended.', 'We couldn’t end this session. Check your sessions and try again.');
    } else {
      run(() => post('end-all'), 'Signed out everywhere.', 'We couldn’t sign you out everywhere. Try again.');
    }
  };
  dialog.showModal();
}

byId('sign-in').onclick = () => run(async () => {
  pause.hidden = true;
  pause.textContent = '';
  const proof = await verify(await post('options', {}, true));
  return post('sign-in', proof);
}, 'Signed in.', 'Sign-in didn’t finish. Try again with a passkey for this site.');

byId('enroll').onsubmit = event => {
  event.preventDefault();
  run(async () => {
    const options = post('enroll-options', { invitation: invitation.value }, true);
    invitation.value = '';
    return post('enroll', await create(await options));
  }, 'Passkey created. Sign in to continue.', 'Registration didn’t finish. Check your invitation and try again.');
};

byId('add').onclick = () => run(async () => {
  const proof = await verify(await post('fresh-options', { device: 0 }, true));
  const options = await post('fresh', proof, true);
  await post('add', await create(options));
}, 'Device added.', 'We couldn’t add a device. Confirm with an existing passkey and try again.');

byId('sign-out').onclick = () => run(() => post('sign-out'), 'Signed out.', 'We couldn’t sign you out. Try again.');
byId('end-all').onclick = () => confirmAction();
byId('second-cancel').onclick = () => run(null, '');
byId('cancel').onclick = () => dialog.close();
byId('retry').onclick = () => run(null, '');
byId('invite').ontoggle = () => { if (!byId('invite').open) invitation.value = ''; };
window.addEventListener('pagehide', () => {
  clearTimeout(retryTimer);
  clearSecond();
  invitation.value = '';
  byId('account').hidden = true;
  dialog.close();
});
window.addEventListener('pageshow', event => { if (event.persisted) location.reload(); });
run(null, '');
