// Only for test browsers without a built-in pretend Face ID (Safari's engine). It makes real signatures with a key kept in the test page.
(() => {
  const b64 = (b) => btoa(String.fromCharCode(...new Uint8Array(b))).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
  const un = (s) => Uint8Array.from(atob(s.replace(/-/g, '+').replace(/_/g, '/')), (c) => c.charCodeAt(0));
  const cat = (...p) => { const o = new Uint8Array(p.reduce((n, x) => n + x.length, 0)); let i = 0; for (const x of p) { o.set(x, i); i += x.length; } return o; };
  const sha = async (d) => new Uint8Array(await crypto.subtle.digest('SHA-256', d));
  const text = (s) => new TextEncoder().encode(s);
  const allowed = () => { if (localStorage.getItem('pretend-face') === 'no') throw new DOMException('cancelled', 'NotAllowedError'); };
  const keys = () => JSON.parse(localStorage.getItem('pretend-keys') ?? '[]');
  const dress = (proto, fields) => { const o = Object.create(proto.prototype); for (const [k, v] of Object.entries(fields)) Object.defineProperty(o, k, { value: v }); return o; };
  const client = (type, challenge) => text(JSON.stringify({ type, challenge: b64(challenge), origin: location.origin, crossOrigin: false }));
  // Safari's test engine may lack these names altogether.
  for (const n of ['PublicKeyCredential', 'AuthenticatorAttestationResponse', 'AuthenticatorAssertionResponse']) if (!window[n]) window[n] = class {};
  if (!navigator.credentials) Object.defineProperty(navigator, 'credentials', { value: {} });
  navigator.credentials.create = async ({ publicKey: o }) => {
    allowed();
    const k = await crypto.subtle.generateKey({ name: 'ECDSA', namedCurve: 'P-256' }, true, ['sign', 'verify']);
    const jwk = await crypto.subtle.exportKey('jwk', k.privateKey);
    const id = crypto.getRandomValues(new Uint8Array(32));
    localStorage.setItem('pretend-keys', JSON.stringify([...keys(), { jwk, id: b64(id), user: b64(o.user.id) }]));
    const cose = cat([0xa5, 1, 2, 3, 0x26, 0x20, 1, 0x21, 0x58, 32], un(jwk.x), [0x22, 0x58, 32], un(jwk.y));
    const auth = cat(await sha(text(o.rp.id)), [0x45, 0, 0, 0, 0], new Uint8Array(16), [0, 32], id, cose);
    const att = cat([0xa3, 0x63], text('fmt'), [0x64], text('none'), [0x67], text('attStmt'), [0xa0, 0x68], text('authData'), [0x58, auth.length], auth);
    return dress(PublicKeyCredential, { id: b64(id), rawId: id.buffer, type: 'public-key',
      response: dress(AuthenticatorAttestationResponse, { attestationObject: att.buffer, clientDataJSON: client('webauthn.create', o.challenge).buffer }) });
  };
  navigator.credentials.get = async ({ publicKey: o }) => {
    allowed();
    // Like a real phone: every PC has a key of its own, and only one that the PC names may answer.
    const wanted = (o.allowCredentials ?? []).map((c) => b64(c.id.buffer ?? c.id)), s = keys().findLast((x) => wanted.length === 0 || wanted.includes(x.id));
    if (!s) throw new DOMException('no such key', 'NotAllowedError');
    const k = await crypto.subtle.importKey('jwk', s.jwk, { name: 'ECDSA', namedCurve: 'P-256' }, false, ['sign']);
    const auth = cat(await sha(text(o.rpId)), [5, 0, 0, 0, 0]);
    const cd = client('webauthn.get', o.challenge);
    const raw = new Uint8Array(await crypto.subtle.sign({ name: 'ECDSA', hash: 'SHA-256' }, k, cat(auth, await sha(cd))));
    const int = (v) => { let i = 0; while (i < 31 && v[i] === 0) i++; v = v.slice(i); if (v[0] & 0x80) v = cat([0], v); return cat([2, v.length], v); };
    const body = cat(int(raw.slice(0, 32)), int(raw.slice(32)));
    return dress(PublicKeyCredential, { id: s.id, rawId: un(s.id).buffer, type: 'public-key', response: dress(AuthenticatorAssertionResponse, {
      authenticatorData: auth.buffer, clientDataJSON: cd.buffer, signature: cat([0x30, body.length], body).buffer, userHandle: un(s.user).buffer }) });
  };
})();
