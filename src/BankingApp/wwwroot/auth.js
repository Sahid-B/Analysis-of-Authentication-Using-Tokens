// Session, token and access-control tests. The backend makes every security decision;
// this file only shows its answers.
const PAGES = ['home', 'customers-page', 'accounts-page', 'transfers', 'laboratory', 'security'];
let session = null;
let currentToken = null; // Kept in memory only: never written to localStorage.

const fromBase64Url = text => {
  const base64 = text.replace(/-/g, '+').replace(/_/g, '/');
  const bytes = Uint8Array.from(atob(base64), character => character.charCodeAt(0));
  return new TextDecoder().decode(bytes);
};
const toBase64Url = text => btoa(String.fromCharCode(...new TextEncoder().encode(text)))
  .replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
const decodeJwt = token => {
  const [header, payload, signature] = token.split('.');
  return { header: JSON.parse(fromBase64Url(header)), payload: JSON.parse(fromBase64Url(payload)), signature };
};
const statusBadge = status =>
  `<span class="status ${status === 200 ? 'ok' : status === 403 ? 'forbidden' : ''}">${status}</span>`;

// ---------- Session ----------
async function startSession() {
  const providers = await (await fetch('/api/auth/providers')).json();
  document.querySelectorAll('[data-provider]').forEach(link => {
    if (providers[link.dataset.provider]) return;
    link.classList.add('disabled');
    link.removeAttribute('href');
    link.querySelector('small').textContent = 'Not configured in .env';
  });
  const response = await fetch('/api/auth/session');
  if (!response.ok) return showLogin();
  session = await response.json();
  sessionStorage.removeItem('logoutEvidence');
  document.body.classList.remove('signed-out');
  renderProfile();
  const requested = location.hash.slice(1);
  show(PAGES.includes(requested) ? requested : 'home');
  await refresh();
}

function showLogin() {
  session = null;
  document.body.classList.add('signed-out');
  $('user-chip').hidden = true;
  show('login');
  if (new URLSearchParams(location.search).get('login') === 'failed')
    notice('The external login was cancelled or could not be completed.', true);
  const evidence = sessionStorage.getItem('logoutEvidence');
  if (evidence) {
    $('logout-evidence').hidden = false;
    renderTests('logout-results', JSON.parse(evidence));
  }
}

// Called by app.js when a banking request answers 401.
function sessionExpired() {
  if (session) showLogin();
}

function renderProfile() {
  const { profile, expiresAt, providerTokens } = session;
  const picture = profile.picture || 'data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7';
  for (const id of ['user-picture', 'profile-picture']) $(id).src = picture;
  $('user-name').textContent = profile.name;
  $('user-provider').textContent = `Signed in with ${profile.provider}`;
  $('profile-provider').textContent = profile.provider;
  $('user-chip').hidden = false;
  const rows = {
    Name: profile.name,
    Email: profile.email ? `${profile.email} (${profile.emailVerified === 'true' ? 'verified' : 'not verified'})` : 'Not shared',
    Subject: profile.subject,
    Permissions: profile.permissions.join(', '),
    'Session expires': new Date(expiresAt).toLocaleTimeString('en-US'),
    'Provider tokens': providerTokens.map(token => `${token.name} (${token.format})`).join(', ')
  };
  $('profile-data').innerHTML = Object.entries(rows)
    .map(([label, value]) => `<dt>${escapeHtml(label)}</dt><dd>${escapeHtml(value)}</dd>`).join('');
  $('github-profile').hidden = profile.provider !== 'GitHub';
  $('auth0-token').hidden = profile.provider !== 'Auth0';
}

// ---------- Tokens ----------
const issueToken = (options = {}) => api('auth/token', 'POST', options).then(result => result.accessToken);

function showToken(token) {
  currentToken = token;
  const { header, payload, signature } = decodeJwt(token);
  // Only a fragment is displayed, so a screenshot never exposes a usable token.
  $('token-preview').textContent = `${token.slice(0, 24)}…[${token.length} characters]…`;
  $('copy-token').disabled = false;
  $('decoded').hidden = false;
  $('jwt-header').textContent = JSON.stringify(header, null, 2);
  $('jwt-payload').textContent = JSON.stringify(payload, null, 2);
  $('jwt-signature').textContent = `${signature.slice(0, 10)}…\n\n${header.alg}(\n  base64url(header) + "." +\n  base64url(payload),\n  ${header.alg === 'HS256' ? 'shared secret key' : 'Auth0 private key'}\n)`;
  const date = seconds => new Date(seconds * 1000).toLocaleString('en-US');
  const claims = [
    ['sub', payload.sub, 'Subject: who the token represents'],
    ['iss', payload.iss, 'Issuer: who created and signed the token'],
    ['aud', [payload.aud].flat().join(', '), 'Audience: API that may accept the token'],
    ['iat', `${payload.iat} = ${date(payload.iat)}`, 'Issued at'],
    ['exp', `${payload.exp} = ${date(payload.exp)}`, 'Expiration: rejected after this moment']
  ];
  $('jwt-claims').innerHTML = table(['Claim', 'Value', 'Meaning'], claims.map(row => row.map(escapeHtml)));
}

// Changes the payload but keeps the original signature.
function tamper(token) {
  const [header, payload, signature] = token.split('.');
  const altered = { ...JSON.parse(fromBase64Url(payload)), sub: 'attacker', permissions: ['bank:read', 'bank:write'] };
  return [header, toBase64Url(JSON.stringify(altered)), signature].join('.');
}

// ---------- Access control tests ----------
// credentials: 'omit' leaves the session cookie out, so only the token is evaluated.
async function probe(scenario, path, expected, token) {
  const response = await fetch(path, {
    credentials: 'omit', headers: token ? { Authorization: `Bearer ${token}` } : {}
  });
  const body = await response.json();
  const detail = body.error ? `${body.code}: ${body.error}` : body.message || 'Data returned';
  return { scenario, request: `GET ${path}`, expected, status: response.status, detail };
}

function renderTests(target, results) {
  $(target).innerHTML = table(['Scenario', 'Request', 'Expected', 'Received', 'Backend response'],
    results.map(result => [escapeHtml(result.scenario), escapeHtml(result.request), result.expected,
      statusBadge(result.status), escapeHtml(result.detail)]));
}

async function runTests() {
  const canWrite = session.profile.permissions.includes('bank:write');
  const valid = await issueToken();
  const readOnly = await issueToken({ permissions: ['bank:read'] });
  const shortLived = await issueToken({ lifetimeSeconds: 1 });
  const wrongIssuer = await issueToken({ simulate: 'wrong-issuer' });
  const wrongAudience = await issueToken({ simulate: 'wrong-audience' });
  const results = [
    await probe('No token', '/api/secure/identity', 401),
    await probe('Valid local JWT', '/api/secure/identity', 200, valid),
    await probe('Valid local JWT on banking data', '/api/accounts', 200, valid),
    await probe('Malformed token', '/api/secure/identity', 401, 'this-is-not-a-jwt'),
    await probe('Modified payload, same signature', '/api/secure/identity', 401, tamper(valid)),
    await probe('Signed token, wrong issuer (iss)', '/api/secure/identity', 401, wrongIssuer),
    await probe('Signed token, wrong audience (aud)', '/api/secure/identity', 401, wrongAudience),
    await probe('Valid token without bank:write', '/api/secure/operator', 403, readOnly)
  ];
  if (canWrite) results.push(await probe('Valid token with bank:write', '/api/secure/operator', 200, valid));
  notice('Waiting for the one-second token to expire…');
  await new Promise(resolve => setTimeout(resolve, 2500));
  results.push(await probe('Expired token', '/api/secure/identity', 401, shortLived));
  if (session.profile.provider === 'Auth0') {
    const { accessToken } = await api('auth/auth0-token');
    const auth0Permissions = decodeJwt(accessToken).payload.permissions || [];
    const expected = permission => auth0Permissions.includes(permission) ? 200 : 403;
    results.push(
      await probe('Auth0 token, bank:read', '/api/secure/identity', expected('bank:read'), accessToken),
      await probe('Auth0 token, bank:write', '/api/secure/operator', expected('bank:write'), accessToken),
      await probe('Auth0 token with modified payload', '/api/secure/identity', 401, tamper(accessToken)));
  }
  renderTests('test-results', results);
  const passed = results.filter(result => result.status === result.expected).length;
  notice(`${passed} of ${results.length} tests returned the expected status code.`, passed !== results.length);
}

// Closes the session and immediately repeats the requests with the old credentials.
async function logout() {
  const oldToken = await issueToken();
  const result = await (await fetch('/auth/logout', { method: 'POST' })).json();
  const withCookie = await fetch('/api/secure/identity');
  const cookieBody = await withCookie.json();
  const evidence = [
    { scenario: 'Browser session after logout', request: 'GET /api/secure/identity', expected: 401,
      status: withCookie.status, detail: cookieBody.error || cookieBody.message },
    await probe('Local JWT issued before logout', '/api/secure/identity', 401, oldToken)
  ];
  sessionStorage.setItem('logoutEvidence', JSON.stringify(evidence)); // Results only, no tokens.
  location.assign(result.redirect);
  if (result.redirect.startsWith('/')) location.reload();
}

$('logout').onclick = event => busy(event.target, logout);
$('issue-token').onclick = event => busy(event.target, async () => showToken(await issueToken()));
$('auth0-token').onclick = event => busy(event.target, async () => showToken((await api('auth/auth0-token')).accessToken));
$('copy-token').onclick = event => busy(event.target, async () => {
  await navigator.clipboard.writeText(currentToken);
  notice('Token copied. Treat it like a password: it works until it expires or you log out.');
});
$('github-profile').onclick = event => busy(event.target, async () => {
  const result = await api('auth/github-profile');
  $('github-result').hidden = false;
  $('github-result').textContent = JSON.stringify(result, null, 2);
});
$('run-tests').onclick = event => busy(event.target, runTests);
$('test-anonymous').onclick = event => busy(event.target, async () => {
  const response = await fetch('/api/accounts', { credentials: 'omit' });
  $('anonymous-result').textContent = `GET /api/accounts\nHTTP ${response.status} ${response.statusText}\n\n${JSON.stringify(await response.json(), null, 2)}`;
});
startSession().catch(error => notice(`The application could not start. ${error.message}`, true));
