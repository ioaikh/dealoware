// Upgrade rehearsal (T09 spec §2.3): the small fixed data set, written and read back through
// the engine's own HTTP API.
//   node records.mjs seed <baseUrl> <stateFile>              writes the records, keeps their ids
//   node records.mjs read <baseUrl> <stateFile> <outFile>     reads each record back, one per kind
//   node records.mjs write <baseUrl> <stateFile>             one write per kind of record, on the
//                                                            upgraded schema, each read back
// The two reads (before and after the new migrations) must be byte-identical. The writes show
// the previous release can still write every kind of record on the new schema, and a second
// participant finds the new listing by search (T11-43).
// Each negotiation is started by the buyer from the seller's listing (T12 spec §11.4), so that
// the parties are the same whatever the release: party A the buyer, party B the seller.
// Throwaway data on a throwaway CI database: the names are example.test addresses.
import { readFileSync, writeFileSync } from 'node:fs';

const [mode, base, stateFile, outFile] = process.argv.slice(2);
if (!['seed', 'read', 'write'].includes(mode) || !base || !stateFile || (mode === 'read' && !outFile)) {
  console.error('usage: node records.mjs seed|write <baseUrl> <stateFile> | read <baseUrl> <stateFile> <outFile>');
  process.exit(2);
}

// A call that did not answer 2xx. Its message holds the status and the answer's text, so that
// the log shows why (T12 spec §11.4, rule 6), with any key or token in the text masked.
class CallFailed extends Error {
  constructor(method, path, status, text) {
    super(`${method} ${path}: HTTP ${status}: ${masked(text)}`);
    this.status = status;
    // Kept for the fallback's check only, and not enumerable: Node prints an uncaught error's
    // enumerable fields, and this text is not masked.
    Object.defineProperty(this, 'text', { value: text, enumerable: false });
  }
}

// No key or token is ever printed: an API key (dlw_...) or a signed token (eyJ...) in an
// answer's text is replaced before the text is shown, and the text is cut at 2,000 characters.
function masked(text) {
  return String(text)
    .replace(/dlw_[A-Za-z0-9_-]+/g, '[an API key, not shown]')
    .replace(/eyJ[A-Za-z0-9_-]*\.[A-Za-z0-9_-]*(\.[A-Za-z0-9_-]*)?/g, '[a token, not shown]')
    .slice(0, 2000);
}

async function call(method, path, { token, body } = {}) {
  const headers = { Accept: 'application/json' };
  if (body !== undefined) headers['Content-Type'] = 'application/json';
  if (token) headers.Authorization = `Bearer ${token}`;
  const res = await fetch(base + path, { method, headers, body: body === undefined ? undefined : JSON.stringify(body) });
  const text = await res.text();
  if (res.status < 200 || res.status > 299) {
    throw new CallFailed(method, path, res.status, text);
  }
  if (!text) return null;
  try {
    return JSON.parse(text);
  } catch {
    // Not the parser's own message: it quotes the text, which may hold a key.
    throw new Error(`${method} ${path}: HTTP ${res.status}, and the answer is not JSON`);
  }
}

const tokenFor = async (apiKey) => (await call('POST', '/auth/token', { body: { apiKey } })).accessToken;

// The start (T12 spec §11.4): the buyer starts from the seller's listing with the new body. A
// release before T12 does not know the new body: it reads the missing counterparty as an empty
// ID and refuses with 400, this message under CounterpartyParticipantId
// (src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs at release-8). On that refusal alone the
// buyer sends the old body, naming the seller, so that the parties are the same on both paths.
// Any other refusal fails the step.
// REMOVE THE FALLBACK in the first pull request after T12's release tag: the previous release
// then has T12, and the old body is refused (T12 plan §4, "After T12's release").
const oldReleaseRefusal = 'Counterparty participant not found or inactive';

function isOldReleaseRefusal(error) {
  if (!(error instanceof CallFailed) || error.status !== 400) return false;
  let answer;
  try {
    answer = JSON.parse(error.text);
  } catch {
    return false;
  }
  const errors = answer && typeof answer === 'object' ? answer.errors : null;
  if (!errors || typeof errors !== 'object') return false;
  return Object.entries(errors).some(([field, messages]) =>
    field.toLowerCase() === 'counterpartyparticipantid'
    && Array.isArray(messages) && messages.includes(oldReleaseRefusal));
}

async function start(buyerToken, artifactId, sellerSub) {
  try {
    const negotiation = await call('POST', '/negotiations', { token: buyerToken, body: { artifactId, callerIntent: 'buy' } });
    console.log('start: new body');
    return negotiation;
  } catch (error) {
    if (!isOldReleaseRefusal(error)) throw error;
  }
  const negotiation = await call('POST', '/negotiations', {
    token: buyerToken,
    body: { artifactId, counterpartyParticipantId: sellerSub, callerIntent: 'buy', counterpartyIntent: 'sell' }
  });
  console.log('start: old body (previous release without T12)');
  return negotiation;
}

if (mode === 'seed') {
  const seller = await call('POST', '/auth/register', { body: { displayName: 'rehearsal.seller@example.test' } });
  const buyer = await call('POST', '/auth/register', { body: { displayName: 'rehearsal.buyer@example.test' } });
  const sellerToken = await tokenFor(seller.apiKey);
  const buyerToken = await tokenFor(buyer.apiKey);
  const artifact = await call('POST', '/artifacts', {
    token: sellerToken,
    body: {
      entities: [{
        name: 'Rehearsal sedan',
        description: 'Fixed record for the upgrade rehearsal',
        properties: [{ name: 'mileage', type: 'number', value: '45000' }]
      }],
      intent: 'sell',
      values: [{ amount: 22000.0, currency: 'USD' }],
      locations: ['Boston']
    }
  });
  const negotiation = await start(buyerToken, artifact.id, seller.sub);
  const offer = await call('POST', `/negotiations/${negotiation.id}/offers`, {
    token: sellerToken,
    body: { amount: 22000.0, currency: 'USD', terms: 'Rehearsal terms, as sent' }
  });
  const strategy = await call('POST', '/strategies', {
    token: sellerToken,
    body: { name: 'Rehearsal strategy', strategyBody: 'Hold at 21000 or above.' }
  });
  writeFileSync(stateFile, JSON.stringify({
    sellerApiKey: seller.apiKey,
    sellerSub: seller.sub,
    artifactId: artifact.id,
    negotiationId: negotiation.id,
    offerId: offer.id,
    strategyId: strategy.id
  }));
  console.log('seeded: 2 participants, 1 artifact, 1 negotiation, 1 offer, 1 strategy');
} else if (mode === 'write') {
  // One write per kind, through the previous release's API on the upgraded schema.
  const s = JSON.parse(readFileSync(stateFile, 'utf8'));
  const token = await tokenFor(s.sellerApiKey);
  const participant = await call('POST', '/auth/register', { body: { displayName: 'rehearsal.after@example.test' } });
  await call('PATCH', '/profile', { token, body: { displayName: 'rehearsal.seller.renamed@example.test' } });
  const artifact = await call('POST', '/artifacts', {
    token,
    body: {
      entities: [{ name: 'Rehearsal van', description: 'Written after the upgrade', properties: [] }],
      intent: 'sell',
      values: [{ amount: 9000.0, currency: 'USD' }],
      locations: ['Boston']
    }
  });
  const buyerToken = await tokenFor(participant.apiKey);
  const negotiation = await start(buyerToken, artifact.id, s.sellerSub);
  const offer = await call('POST', `/negotiations/${negotiation.id}/offers`, {
    token,
    body: { amount: 8500.0, currency: 'USD', terms: 'Written after the upgrade' }
  });
  const strategy = await call('POST', '/strategies', { token, body: { name: 'After', strategyBody: 'Written after the upgrade.' } });
  await call('PUT', `/strategies/${s.strategyId}`, { token, body: { name: 'Rehearsal strategy', strategyBody: 'Changed after the upgrade.' } });
  await call('POST', `/offers/${offer.id}/decline`, { token: buyerToken });
  // T11-43: the second participant searches for a word of the listing written on the new
  // schema, with its word list and indexes in place, and finds it.
  const found = await call('GET', `/search/artifacts?q=${encodeURIComponent('van')}&limit=100`, { token: buyerToken });
  if (!Array.isArray(found.results) || !found.results.some((r) => r.id === artifact.id)) {
    throw new Error('the search did not find the listing written after the upgrade');
  }
  // Read each write back.
  const profile = await call('GET', '/profile', { token });
  if (profile.displayName !== 'rehearsal.seller.renamed@example.test') throw new Error('the profile write did not hold');
  await call('GET', `/artifacts/${artifact.id}`, { token });
  await call('GET', `/negotiations/${negotiation.id}`, { token });
  const declined = await call('GET', `/offers/${offer.id}`, { token });
  if (String(declined.status).toLowerCase() !== 'declined') throw new Error('the offer decline did not hold');
  await call('GET', `/strategies/${strategy.id}`, { token });
  const changed = await call('GET', `/strategies/${s.strategyId}`, { token });
  if (changed.strategyBody !== 'Changed after the upgrade.') throw new Error('the strategy update did not hold');
  console.log('written and read back: participant, profile, artifact, negotiation, offer and its decline, strategy and its update; the artifact found by search');
} else {
  const s = JSON.parse(readFileSync(stateFile, 'utf8'));
  // The token is fresh each time, so it is not part of what is compared.
  const token = await tokenFor(s.sellerApiKey);
  const records = {
    profile: await call('GET', '/profile', { token }),
    artifact: await call('GET', `/artifacts/${s.artifactId}`, { token }),
    negotiation: await call('GET', `/negotiations/${s.negotiationId}`, { token }),
    offer: await call('GET', `/offers/${s.offerId}`, { token }),
    strategy: await call('GET', `/strategies/${s.strategyId}`, { token })
  };
  writeFileSync(outFile, JSON.stringify(records, null, 2) + '\n');
  console.log(`read back: ${Object.keys(records).join(', ')}`);
}
