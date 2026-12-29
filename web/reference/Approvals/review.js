'use strict';
const title = document.querySelector('#title');
const message = document.querySelector('#message');
const details = document.querySelector('#details');
const next = document.querySelector('#next');
const cancel = document.querySelector('#cancel');
let question;
let revision = 0;
function show(heading, text, label, description) {
  title.textContent = heading;
  message.textContent = text;
  details.textContent = description ?? '';
  details.hidden = !description;
  next.textContent = label ?? '';
  next.hidden = !label;
  cancel.hidden = !question;
  title.focus();
}
function clear() {
  revision++;
  question = undefined;
  show('Review closed', 'Use your passkey to open the current request.', 'View request');
}
window.addEventListener('pagehide', clear);
cancel.addEventListener('click', clear);
async function post(path, input) {
  const response = await fetch(path, {method:'POST', credentials:'same-origin', cache:'no-store',
    redirect:'error', headers:{'Content-Type':'application/json'}, body:JSON.stringify(input)});
  if (!response.ok) throw new Error();
  return response.json();
}
async function answer(item) {
  const publicKey = PublicKeyCredential.parseRequestOptionsFromJSON(item.options);
  const credential = await navigator.credentials.get({publicKey});
  return post('/finish', {step:item.step, handle:item.handle, credential:credential.toJSON()});
}
next.addEventListener('click', async () => {
  const current = ++revision;
  next.disabled = true;
  cancel.disabled = true;
  try {
    const item = question ?? await post('/start', {});
    if (current !== revision) return;
    const reply = await answer(item);
    if (current !== revision) return;
    question = undefined;
    if (reply.step === 'complete') {
      show('Review complete', 'All required approvals have been recorded. The operator can now issue this key.');
    } else if (reply.step === 'recorded') {
      show('Your approval is recorded', 'A different person must review this request before the key can be issued.');
    } else if (reply.step === 'approve' && typeof reply.description === 'string' && reply.description.length) {
      question = reply;
      show('Check these permissions', 'Approve only if the program, public key, expiry and every permission are correct.',
        'Approve this key', reply.description);
    } else if (reply.step === 'view-second' || reply.step === 'approve-second') {
      question = reply;
      show('Use your second device', 'Your account requires both devices. Together they count as one person.',
        reply.step === 'view-second' ? 'Continue review' : 'Confirm approval', details.textContent);
    } else throw new Error();
  } catch {
    question = undefined;
    show('Review interrupted', 'The result could not be confirmed. Check with the operator before trying again.', 'View request');
  } finally {
    next.disabled = false;
    cancel.disabled = false;
  }
});
