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

async function post(path, input) {
  const response = await fetch(path, {method:'POST', credentials:'same-origin', cache:'no-store',
    redirect:'error', headers:{'Content-Type':'application/json'}, body:JSON.stringify(input),
    signal:AbortSignal.timeout(30000)});
  if (!response.ok) return null;
  return response.json();
}

export function startReview(phoneKey) {
  const stage = document.querySelector('#stage');
  const privateStage = stage.textContent;
  const title = document.querySelector('#title');
  const message = document.querySelector('#message');
  const details = document.querySelector('#details');
  const next = document.querySelector('#next');
  const cancel = document.querySelector('#cancel');
  let question;
  let review;
  let revision = 0;
  let expiry;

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
    clearTimeout(expiry);
    revision++;
    question = undefined;
    review = undefined;
    next.disabled = false;
    cancel.disabled = false;
    show('Review closed', 'Use your passkey to open the current request.', 'View request');
  }

  function pending(reply) {
    question = reply;
    expiry = setTimeout(() => {
      clear();
      show('Review timed out', 'The two-minute limit passed before confirmation. Read the request again before deciding.', 'Reopen request');
    }, 120000);
  }

  window.addEventListener('pagehide', clear);
  cancel.addEventListener('click', clear);
  next.disabled = false;
  next.addEventListener('click', async () => {
    if (next.disabled || next.hidden) return;
    const current = ++revision;
    clearTimeout(expiry);
    next.disabled = true;
    cancel.disabled = true;
    const approval = Boolean(review);
    const stopped = approval ? 'Confirmation stopped' : 'Request did not open';
    let reason = 'The review service did not open the request. Check with the operator.';
    try {
      const item = question ?? await post('/start', {});
      if (current !== revision) return;
      if (!item || (!question && item.step !== 'view')) throw new Error();
      reason = 'The browser could not prepare the passkey request.';
      const publicKey = PublicKeyCredential.parseRequestOptionsFromJSON(item.options);
      if (phoneKey && !item.step.endsWith('-second') && !publicKey.allowCredentials?.length) {
        publicKey.allowCredentials = [{type:'public-key', id:phoneKey}];
        publicKey.hints = ['hybrid'];
      }
      message.textContent = approval ? 'Confirm this change with your passkey.' : 'Use your passkey to open the request.';
      reason = 'The passkey prompt did not finish. No approval was sent.';
      const credential = await navigator.credentials.get({publicKey});
      if (current !== revision) return;
      if (!credential) throw new Error();
      const answer = {step:item.step, handle:item.handle, credential:credential.toJSON()};
      reason = approval ? 'The connection ended without a confirmed result. Check the result with the operator before retrying.'
        : 'The service did not confirm access to this request.';
      const reply = await post('/finish', answer);
      if (current !== revision) return;
      if (!reply) {
        reason = approval ? 'The service did not confirm approval. Check with the operator. Each passkey request lasts two minutes.'
          : 'The service did not accept the viewing passkey request. Check the passkey and the two-minute limit.';
        throw new Error();
      }
      question = undefined;
      if ((item.step === 'view' || item.step === 'view-second') && reply.step === 'approve') {
        review = changes.get(reply.change);
        if (!review || typeof reply.description !== 'string' || !reply.description.trim()) throw new Error();
        pending(reply);
        show(review.heading, review.message + ' Use the button below and confirm with your passkey within two minutes.',
          review.approve, reply.description);
      } else if ((item.step === 'view' && reply.step === 'view-second')
        || (item.step === 'approve' && reply.step === 'approve-second')) {
        pending(reply);
        show('Use your second device', 'Your account requires both devices. Together they count as one person.',
          review?.confirm ?? 'Continue review', review && details.textContent);
      } else if (approval && reply.step === 'complete') {
        show('Review complete', review.complete);
      } else if (approval && reply.step === 'recorded') {
        show('Your approval is recorded', review.recorded);
      } else throw new Error();
    } catch {
      if (current !== revision) return;
      clearTimeout(expiry);
      question = undefined;
      review = undefined;
      show(stopped, reason);
    } finally {
      if (current === revision) {
        next.disabled = false;
        cancel.disabled = false;
      }
    }
  });
}
