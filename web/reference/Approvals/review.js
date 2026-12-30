'use strict';
const stage = document.querySelector('#stage');
const privateStage = stage.textContent;
const title = document.querySelector('#title');
const message = document.querySelector('#message');
const details = document.querySelector('#details');
const next = document.querySelector('#next');
const cancel = document.querySelector('#cancel');
const changes = new Map([
  ['program-key', {
    stage:'Program key', heading:'Check these permissions',
    message:'Approve only if the program, public key, expiry and every permission are correct.',
    approve:'Approve this key', confirm:'Confirm key approval',
    recorded:'A different person must also review this program key.',
    complete:'All required approvals for this program key have been recorded.'
  }],
  ['action-permissions', {
    stage:'Action permissions', heading:'Check action permissions',
    message:'Check who can perform each action. Approve only if every permission is correct.',
    approve:'Approve action permissions', confirm:'Confirm action permissions',
    recorded:'A different person must also review these action permissions.',
    complete:'All required approvals for these action permissions have been recorded.'
  }],
  ['public-addresses', {
    stage:'Public addresses', heading:'Check public addresses',
    message:'Check each address. Approve only if every change to public access is intentional.',
    approve:'Approve public addresses', confirm:'Confirm public addresses',
    recorded:'A different person must also review these public addresses.',
    complete:'All required approvals for these public addresses have been recorded.'
  }]
]);
let question;
let review;
let revision = 0;
function show(heading, text, label, description) {
  stage.textContent = review?.stage ?? privateStage;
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
  review = undefined;
  next.disabled = false;
  cancel.disabled = false;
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
async function answer(item, current) {
  const publicKey = PublicKeyCredential.parseRequestOptionsFromJSON(item.options);
  const credential = await navigator.credentials.get({publicKey});
  if (current !== revision) return;
  return post('/finish', {step:item.step, handle:item.handle, credential:credential.toJSON()});
}
next.addEventListener('click', async () => {
  const current = ++revision;
  next.disabled = true;
  cancel.disabled = true;
  try {
    const item = question ?? await post('/start', {});
    if (current !== revision) return;
    if (!question && item.step !== 'view') throw new Error();
    const reply = await answer(item, current);
    if (current !== revision) return;
    question = undefined;
    if ((item.step === 'view' || item.step === 'view-second') && reply.step === 'approve') {
      review = changes.get(reply.change);
      if (!review || typeof reply.description !== 'string' || !reply.description.trim()) throw new Error();
      question = reply;
      show(review.heading, review.message, review.approve, reply.description);
    } else if ((item.step === 'view' && reply.step === 'view-second')
      || (item.step === 'approve' && reply.step === 'approve-second')) {
      question = reply;
      show('Use your second device', 'Your account requires both devices. Together they count as one person.',
        review?.confirm ?? 'Continue review', review && details.textContent);
    } else if (review && reply.step === 'complete') {
      show('Review complete', review.complete);
    } else if (review && reply.step === 'recorded') {
      show('Your approval is recorded', review.recorded);
    } else throw new Error();
  } catch {
    if (current !== revision) return;
    question = undefined;
    review = undefined;
    show('Review interrupted', 'The result could not be confirmed. Check with the operator before trying again.', 'View request');
  } finally {
    if (current === revision) {
      next.disabled = false;
      cancel.disabled = false;
    }
  }
});
