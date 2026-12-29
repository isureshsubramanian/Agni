namespace AgniWeb.Front;

internal static class AccountPage
{
    internal const string Html = """
        <!doctype html>
        <html lang="en">
        <head>
          <meta charset="utf-8">
          <meta name="viewport" content="width=device-width, initial-scale=1">
          <meta name="color-scheme" content="light dark">
          <title>Agni account</title>
          <link rel="stylesheet" href="/agni-account/style">
          <script defer src="/agni-account/script"></script>
        </head>
        <body>
          <svg width="0" height="0" aria-hidden="true" class="symbols">
            <symbol id="key" viewBox="0 0 24 24"><path d="M14 13a6 6 0 1 0-3-3l-8 8v4h4v-3h3v-2h1z"/><circle cx="17" cy="7" r="1"/></symbol>
            <symbol id="exit" viewBox="0 0 24 24"><path d="M10 4H4v16h6m5-13 5 5-5 5M8 12h12"/></symbol>
            <symbol id="plus" viewBox="0 0 24 24"><path d="M5 12h14M12 5v14"/></symbol>
            <symbol id="trash" viewBox="0 0 24 24"><path d="M3 6h18M9 6V3h6v3M6 6l1 15h10l1-15m-8 4v7m4-7v7"/></symbol>
            <symbol id="clock" viewBox="0 0 24 24"><circle cx="12" cy="12" r="9"/><path d="M12 7v5l3 2"/></symbol>
          </svg>
          <header>
            <div class="brand">
              <svg width="30" height="32" viewBox="0 0 30 32" aria-hidden="true">
                <path fill="currentColor" d="M15 0c2 9-13 11-13 21 0 5 4 10 10 11-4-5 1-9 4-13 4 5 6 8 3 13 7-2 10-7 9-13C27 11 20 7 15 0Z"/>
                <path fill="var(--paper)" opacity=".7" d="M12 13c2-2 4-4 5-7 2 6-3 8-7 11Z"/>
              </svg>
              Agni <span>Account</span>
            </div>
            <div class="site">
              <svg viewBox="0 0 24 24" aria-hidden="true"><rect x="5" y="10" width="14" height="11" rx="2"/><path d="M8 10V7a4 4 0 0 1 8 0v3"/></svg>
              localhost
            </div>
          </header>
          <main>
            <noscript>Enable JavaScript to use this account page.</noscript>
            <p id="notice" role="status" aria-atomic="true">Checking your sign-in…</p>
            <p id="error" role="alert"></p>
            <button type="button" id="retry" hidden>Try again</button>
            <div id="content">
              <section id="welcome" class="card" aria-labelledby="title" hidden>
                <svg class="illustration" viewBox="0 0 220 102" aria-hidden="true">
                  <g fill="none" stroke="currentColor">
                    <ellipse cx="110" cy="51" rx="97" ry="23" transform="rotate(-12 110 51)" opacity=".24"/>
                    <circle cx="110" cy="51" r="47" stroke-dasharray="2 6" opacity=".5"/>
                    <circle cx="110" cy="51" r="38" fill="var(--soft)" stroke-opacity=".3"/>
                    <path d="M35 28h10m-5-5v10m126 43h12m-6-6v12" stroke-width="2" stroke-linecap="round"/>
                  </g>
                  <g fill="currentColor"><circle cx="61" cy="79" r="3"/><circle cx="188" cy="22" r="3"/></g>
                  <g transform="rotate(10 110 51)">
                    <path fill="currentColor" fill-rule="evenodd" d="M109 54a16 16 0 1 1 8 7l-13 13h-14V62Zm14-9a5 5 0 1 0 0-10 5 5 0 1 0 0 10"/>
                    <path d="m95 66 13-13" stroke="var(--soft)" stroke-width="2" stroke-linecap="round"/>
                  </g>
                </svg>
                <h1 id="title">Sign in with a passkey</h1>
                <p>Use your device’s screen lock or a security key to sign in to this site.</p>
                <p id="sign-in-pause" role="status" aria-atomic="true" tabindex="-1" hidden></p>
                <button id="sign-in" type="button" class="primary needs-key" aria-describedby="sign-in-pause">
                  <svg aria-hidden="true"><use href="#key"/></svg>Sign in
                </button>
                <details id="invite">
                  <summary>Have an invitation?</summary>
                  <form id="enroll" autocomplete="off">
                    <p>For a protected account, have the operator witness setup on both devices.</p>
                    <label for="invitation">Invitation code</label>
                    <input id="invitation" type="password" autocomplete="off" autocapitalize="off" spellcheck="false" required>
                    <button type="submit" class="needs-key"><svg aria-hidden="true"><use href="#plus"/></svg>Create passkey</button>
                  </form>
                </details>
              </section>
              <section id="second-step" class="card" aria-labelledby="second-title" hidden>
                <h1 id="second-title" tabindex="-1">Use a second device</h1>
                <p id="second-instructions"></p>
                <button id="second" type="button" class="primary needs-key" aria-describedby="second-instructions">
                  <svg aria-hidden="true"><use href="#key"/></svg><span></span>
                </button>
                <button id="second-cancel" type="button">Cancel</button>
              </section>
              <section id="account" hidden aria-labelledby="account-title">
                <div class="heading">
                  <h1 id="account-title" tabindex="-1">Account access</h1>
                  <button id="sign-out" type="button"><svg aria-hidden="true"><use href="#exit"/></svg>Sign out</button>
                </div>
                <div class="columns">
                  <section class="card" aria-labelledby="device-title">
                    <h2 id="device-title"><svg aria-hidden="true"><use href="#key"/></svg>Passkeys</h2>
                    <p id="ordinary">Confirm with a passkey before adding or removing a device.</p>
                    <p id="managed" hidden>This protected account requires both devices. Contact the operator to change or replace either one.</p>
                    <ul id="devices"></ul>
                    <button id="add" class="primary needs-key" type="button"><svg aria-hidden="true"><use href="#plus"/></svg>Add device</button>
                  </section>
                  <section class="card" aria-labelledby="session-title">
                    <h2 id="session-title"><svg aria-hidden="true"><use href="#clock"/></svg>Active sessions</h2>
                    <p>Each time below shows when a session started, in your local time.</p>
                    <ul id="sessions"></ul>
                    <button id="end-all" type="button" class="danger"><svg aria-hidden="true"><use href="#exit"/></svg>Sign out everywhere</button>
                  </section>
                </div>
              </section>
              <p id="unsupported" hidden>Passkeys require a compatible browser. Open this page in an up-to-date browser to continue.</p>
            </div>
          </main>
          <template id="device-row">
            <li>
              <span></span>
              <button type="button" class="danger needs-key"><svg aria-hidden="true"><use href="#trash"/></svg>Remove</button>
            </li>
          </template>
          <template id="session-row">
            <li>
              <time></time>
              <button type="button"><svg aria-hidden="true"><use href="#exit"/></svg>Sign out</button>
            </li>
          </template>
          <dialog id="confirm" aria-labelledby="question" aria-describedby="consequence">
            <h2 id="question"></h2>
            <p id="consequence"></p>
            <div class="actions">
              <button id="cancel" type="button" autofocus>Cancel</button>
              <button id="proceed" type="button" class="danger"><svg aria-hidden="true"><use/></svg><span></span></button>
            </div>
          </dialog>
        </body>
        </html>
        """;

    internal const string Script = """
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
        """;

    internal const string Styles = """
        :root {
          color-scheme: light dark;
          --base: #f5f7fb;
          --paper: #fff;
          --ink: #12203b;
          --muted: #51617b;
          --line: #dbe2ed;
          --control: #a0aec3;
          --accent: #3056d7;
          --on-accent: #fff;
          --soft: #ebf0ff;
          --danger: #ad3041;
          --shadow: 0 12px 34px -15px rgb(31 47 87 / 18%);
          font: 100%/1.55 system-ui, sans-serif;
        }
        @media (prefers-color-scheme: dark) {
          :root {
            --base: #0e1522;
            --paper: #172135;
            --ink: #f1f5ff;
            --muted: #b6c3da;
            --line: #33425c;
            --control: #788aa8;
            --accent: #a5baff;
            --on-accent: #122143;
            --soft: #223461;
            --danger: #ffadb5;
            --shadow: 0 12px 34px -15px rgb(0 0 0 / 46%);
          }
        }
        * { box-sizing: border-box; }
        [hidden], :is(#notice,#error):empty { display: none; }
        body, h1, h2, p, ul { margin: 0; }
        body { background: var(--base); color: var(--ink); overflow-wrap: anywhere; }
        header, .brand, .site, .heading, h2, .actions, li, button {
          display: flex; align-items: center; gap: .6rem;
        }
        header, .heading, li { justify-content: space-between; }
        header {
          padding: 1rem max(1.1rem, (100% - 66rem) / 2);
          background: var(--paper); border-bottom: 1px solid var(--line);
        }
        .brand { font-size: 1.3rem; font-weight: 750; letter-spacing: -.04em; }
        .brand svg, h2 svg, .illustration { color: var(--accent); }
        .brand span {
          border-left: 1px solid var(--line); padding-left: 1rem; margin-left: .4rem;
          color: var(--muted); font-size: .95rem; font-weight: 500; letter-spacing: 0;
        }
        .site { gap: .35rem; font-size: .875rem; color: var(--muted); }
        .symbols { position: absolute; }
        :is(.site,button,h2) svg {
          width: 1.2rem; height: 1.2rem; flex: none; fill: none; stroke: currentColor;
          stroke-width: 1.8; stroke-linecap: round; stroke-linejoin: round;
        }
        main { width: min(100% - 2rem, 57rem); margin: clamp(2rem, 10vh, 7rem) auto 3rem; }
        h1, h2 { line-height: 1.23; letter-spacing: -.035em; }
        h1 { font-size: clamp(1.55rem, 4vw, 1.95rem); }
        h2 { font-size: 1.25rem; }
        h2 svg { width: 1.4rem; height: 1.4rem; }
        p { margin: .75rem 0 1.5rem; color: var(--muted); }
        button, input {
          min-height: 2.85rem; padding: .65rem 1rem; border-radius: .65rem;
          font: inherit; font-size: .95rem; line-height: 1.4;
          background: var(--paper); color: var(--ink); border: 1px solid var(--control);
        }
        button {
          justify-content: center; cursor: pointer; font-weight: 610; gap: .5rem;
          transition: background-color .15s, border-color .15s, box-shadow .15s;
        }
        button.primary { background: var(--accent); color: var(--on-accent); border-color: transparent; }
        button.danger, #error { color: var(--danger); }
        button:enabled:hover { border-color: currentColor; box-shadow: 0 0 0 2px var(--soft); }
        button:enabled:hover:not(.primary) { background-color: var(--soft); }
        button:disabled { cursor: not-allowed; opacity: .65; }
        :focus-visible { outline: 3px solid var(--accent); outline-offset: 4px; }
        .card, dialog {
          padding: clamp(1.25rem, 4vw, 2rem);
          color: var(--ink); background: var(--paper); border-radius: 1.25rem;
          border: 1px solid var(--line); box-shadow: var(--shadow);
        }
        #welcome, #second-step, #notice, #error, #unsupported {
          max-width: 28rem; margin-inline: auto; text-align: center;
        }
        #notice, #error, #unsupported { padding: .7rem 1rem; font-weight: 500; }
        #notice, #sign-in-pause { background: var(--soft); color: var(--accent); border-radius: .8rem; }
        #sign-in-pause { padding: .75rem; font-weight: 500; }
        #retry { margin-inline: auto; }
        #second-cancel { margin-top: .75rem; }
        #welcome p { max-width: 21rem; margin-inline: auto; }
        .illustration { width: min(100%, 14rem); display: block; margin: 0 auto 1rem; }
        #welcome button, input, .card > button { width: 100%; }
        details { margin-top: 1.5rem; padding-top: 1rem; border-top: 1px solid var(--line); }
        summary { cursor: pointer; color: var(--accent); font-weight: 600; padding-block: .5rem; }
        summary:hover { text-decoration: underline; }
        form { text-align: left; margin-top: .75rem; }
        label { display: block; font-weight: 600; }
        input { display: block; margin: .4rem 0 1rem; font-size: 1rem; }
        .heading, .actions { flex-wrap: wrap; }
        .heading { margin-bottom: 1.5rem; }
        .columns { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 1.25rem; }
        .columns .card { display: flex; flex-direction: column; }
        .columns p { font-size: .95rem; }
        ul { padding: 0; list-style: none; margin-bottom: 1.5rem; }
        li {
          flex-wrap: wrap; padding-block: .65rem; min-height: 4.2rem;
          border-top: 1px solid var(--line); font-variant-numeric: tabular-nums;
        }
        li button { padding: .4rem .65rem; min-height: 2.65rem; font-size: .9rem; border-color: var(--line); }
        .columns .card > button { margin-top: auto; }
        dialog { width: min(100% - 2rem, 27rem); }
        dialog::backdrop { background: rgb(7 17 42 / 52%); }
        .actions { justify-content: flex-end; }
        @media (max-width: 46rem) {
          .columns { grid-template-columns: minmax(0, 1fr); }
          main { margin-top: 2rem; }
        }
        @media (max-width: 22rem) {
          .brand span { display: none; }
          .actions button { width: 100%; }
        }
        @media (prefers-reduced-motion: reduce) { button { transition: none; } }
        """;
}
