// A charging ticket, in the browser: its payload in CBOR, and the request for
// it - a COSE_Sign (RFC 9052, tag 98) signed twice, once with the ticket's own
// key to show it is held, once with one of the driver's account keys to show
// whose it is. The EMSP takes the second signature off and puts its own in its
// place; see EMSP/Tickets on the server.
//
// Each key signs with its own algorithm: the composite of ML-DSA-44 and
// Ed25519 (-58, see composite.ts) where the EMSP accepts it - by default the
// only one it does - or ES256 on P-256, of the keys made before.
//
// No DOM in here: this runs under Node as well, which is how it is tested.

import { decode, encode, Tagged, type CBORMap, type CBORValue } from './cbor';
import { compositeSign, compositeVerify, generateCompositeKey, MLDSA44_ED25519 } from './composite';
import type { Bytes, SigningKey } from './pkcs';

const subtle = globalThis.crypto.subtle;

/** The CBOR tag of a COSE_Sign. */
export const COSE_SIGN_TAG = 98;

/** ECDSA on P-256 with SHA-256. */
export const ES256 = -7;

/** What the body's protected header says the payload is. */
export const TICKET_CONTENT_TYPE = 'application/charging-ticket+cbor';

/** The key identifier of a ticket's own signature: the key in the payload. */
export const TICKET_KEY_ID: Bytes = new TextEncoder().encode('ticket');

/** The version of the payload a ticket is written in: 3, its key of any algorithm the EMSP accepts. */
export const TICKET_VERSION = 3;

/** The names of the algorithms, as the EMSP lists the ones it accepts. */
export const ALGORITHM_NAMES: Readonly<Record<number, string>> = { [MLDSA44_ED25519]: 'ML-DSA-44-Ed25519', [ES256]: 'ES256' };

/**
 * A ticket's key pair: of the composite, or on P-256 - the private half of
 * either kept to be handed to the driver.
 */
export type TicketKey =
    | { alg: -7;   privateKey: CryptoKey;  publicKey: CryptoKey }
    | { alg: -58;  privateKey: Bytes;      publicKey: Bytes };


/**
 * Where a charge with a ticket may be made: each condition given holds, and
 * of a list one entry. Whoever does not know a condition does not charge.
 */
export interface TicketConditions {
    /** The kind of current: every connector of the EVSE AC, or every one DC. */
    current?:    'AC' | 'DC';
    /** The countries of the location, ISO 3166-1 alpha-2: "DE". */
    countries?:  string[];
    /** The charge point operators: "DE*GEF". */
    cpos?:       string[];
    /** The EVSEs, by their ids: "DE*GEF*E2*1". */
    evses?:      string[];
}


/** What a charging ticket says. */
export interface TicketSpec {
    /** Sixteen random bytes. */
    id:           Bytes;
    /** The EMSP it is good with, as its party: "DE*GDF". */
    emsp:         string;
    /** The ticket's public key: on P-256, or of the composite as its 1344 bytes. */
    publicKey:    CryptoKey | Bytes;
    notBefore:    Date;
    notAfter:     Date;
    maxKW?:       number;
    maxMinutes?:  number;
    maxKWh?:      number;
    conditions?:  TicketConditions;
    /** The version to write: TICKET_VERSION, unless a key on P-256 is to be written as version 2 was. */
    version?:     number;
}

/** One signature of a COSE_Sign, as it came. */
export interface Signature {
    protected:  Bytes;
    kid:        Bytes | null;
    alg:        number | null;
    value:      Bytes;
}

/** A COSE_Sign, as it came. */
export interface SignMessage {
    protected:   Bytes;
    payload:     Bytes;
    signatures:  Signature[];
}


/** A fresh key pair on P-256 for one ticket, its private half exportable to be handed to the driver. */
export function generateTicketKey(): Promise<CryptoKeyPair> {
    return subtle.generateKey({ name: 'ECDSA', namedCurve: 'P-256' }, true, [ 'sign', 'verify' ]);
}

/**
 * A fresh key pair for one ticket, of the first algorithm the EMSP accepts
 * that this page knows: the composite where it is among them, a key on P-256
 * otherwise.
 */
export async function newTicketKey(algorithms: readonly string[]): Promise<TicketKey> {

    if (algorithms.includes(ALGORITHM_NAMES[MLDSA44_ED25519]!)) {
        const pair = generateCompositeKey();
        return { alg: -58, privateKey: pair.privateKey, publicKey: pair.publicKey };
    }

    if (!algorithms.includes(ALGORITHM_NAMES[ES256]!))
        throw new Error(`The EMSP accepts keys of ${algorithms.join(', ')}, and this page makes keys of ML-DSA-44-Ed25519 and of ES256.`);

    const pair = await generateTicketKey();
    return { alg: -7, privateKey: pair.privateKey, publicKey: pair.publicKey };

}

/** Sixteen random bytes: a ticket's id. */
export function newTicketId(): Bytes {
    return globalThis.crypto.getRandomValues(new Uint8Array(16));
}

/** The payload of a ticket, as deterministic CBOR. */
export async function ticketPayload(spec: TicketSpec): Promise<Bytes> {

    let key: CBORMap;

    if (spec.publicKey instanceof Uint8Array)
        key = new Map<number | string, CBORValue>([
                  [  1, 7 ],                // kty: AKP
                  [  3, MLDSA44_ED25519 ],  // alg: ML-DSA-44-Ed25519
                  [ -1, spec.publicKey ]    // pub
              ]);

    else {
        const jwk = await subtle.exportKey('jwk', spec.publicKey);
        key = new Map<number | string, CBORValue>([
                  [  1, 2 ],                // kty: EC2
                  [ -1, 1 ],                // crv: P-256
                  [ -2, fromBase64URL(jwk.x!) ],
                  [ -3, fromBase64URL(jwk.y!) ]
              ]);
    }

    const payload: CBORMap = new Map<number | string, CBORValue>([
        [ 'typ',  'ChargingTicket' ],
        [ 'v',    spec.version ?? TICKET_VERSION ],
        [ 'id',   spec.id ],
        [ 'emsp', spec.emsp ],
        [ 'key',  key ],
        [ 'nbf',  Math.floor(spec.notBefore.getTime() / 1000) ],
        [ 'exp',  Math.floor(spec.notAfter. getTime() / 1000) ]
    ]);

    const limits: CBORMap = new Map();

    if (spec.maxKW      !== undefined) limits.set('kW',      spec.maxKW);
    if (spec.maxMinutes !== undefined) limits.set('minutes', spec.maxMinutes);
    if (spec.maxKWh     !== undefined) limits.set('kWh',     spec.maxKWh);

    if (limits.size > 0)
        payload.set('limits', limits);

    const conditions: CBORMap = new Map();
    const given = spec.conditions ?? {};

    if (given.current   !== undefined)                                conditions.set('current',   given.current);
    if (given.countries !== undefined && given.countries.length > 0)  conditions.set('countries', [ ...given.countries ]);
    if (given.cpos      !== undefined && given.cpos.length      > 0)  conditions.set('cpos',      [ ...given.cpos ]);
    if (given.evses     !== undefined && given.evses.length     > 0)  conditions.set('evses',     [ ...given.evses ]);

    if (conditions.size > 0)
        payload.set('conditions', conditions);

    return encode(payload);

}

/**
 * A ticket request: the payload signed with the ticket's own key and with
 * an account key, named by the SHA-256 of its certificate.
 */
export async function ticketRequest(payload:       Bytes,
                                    ticketKey:     CryptoKey | SigningKey,
                                    accountKey:    CryptoKey | SigningKey,
                                    accountKeyId:  Bytes): Promise<Bytes> {

    const body = encode(new Map<number | string, CBORValue>([ [ 3, TICKET_CONTENT_TYPE ] ]));

    return encode(new Tagged(COSE_SIGN_TAG, [
        body,
        new Map(),
        payload,
        [
            await sign(ticketKey,  TICKET_KEY_ID, body, payload),
            await sign(accountKey, accountKeyId,  body, payload)
        ]
    ]));

}

/** One COSE_Signature over a body and its payload, of the algorithm of the key: a bare CryptoKey is one on P-256. */
export async function sign(key: CryptoKey | SigningKey, kid: Bytes, body: Bytes, payload: Bytes): Promise<CBORValue> {

    const signing  = key instanceof CryptoKey ? { alg: -7 as const, privateKey: key } : key;
    const header   = encode(new Map<number | string, CBORValue>([ [ 1, signing.alg ], [ 4, kid ] ]));
    const data     = toBeSigned(body, header, payload);

    const value    = signing.alg === MLDSA44_ED25519
                         ? compositeSign(signing.privateKey, data)
                         : new Uint8Array(await subtle.sign({ name: 'ECDSA', hash: 'SHA-256' }, signing.privateKey, data));

    return [ header, new Map(), value ];

}

/** The Sig_structure a signature of a COSE_Sign is made over, the external data empty. */
export function toBeSigned(body: Bytes, header: Bytes, payload: Bytes): Bytes {
    return encode([ 'Signature', body, header, new Uint8Array(0), payload ]);
}

/** A COSE_Sign, read: a ticket as the EMSP handed it back. */
export function decodeSign(bytes: Bytes): SignMessage {

    let value = decode(bytes);

    if (value instanceof Tagged) {
        if (value.tag !== COSE_SIGN_TAG)
            throw new SyntaxError(`tagged ${value.tag}, and not as a COSE_Sign (98)`);
        value = value.value;
    }

    if (!Array.isArray(value) || value.length !== 4 || !(value[0] instanceof Uint8Array) || !(value[2] instanceof Uint8Array) || !Array.isArray(value[3]))
        throw new SyntaxError('no COSE_Sign: an array of the protected header, the unprotected one, the payload and the signatures');

    return {
        protected:   value[0],
        payload:     value[2],
        signatures:  value[3].map(signature => {

                         if (!Array.isArray(signature) || !(signature[0] instanceof Uint8Array) || !(signature[2] instanceof Uint8Array))
                             throw new SyntaxError('no COSE_Signature');

                         const header = signature[0].length === 0 ? new Map() : decode(signature[0]);
                         const kid    = header instanceof Map ? header.get(4) : null;
                         const alg    = header instanceof Map ? header.get(1) : null;

                         return {
                             protected:  signature[0],
                             kid:        kid instanceof Uint8Array ? new Uint8Array(kid) : null,
                             alg:        typeof alg === 'number' ? alg : null,
                             value:      signature[2]
                         };

                     })
    };

}

/**
 * Whether a signature of a COSE_Sign is by the given public key, in the
 * algorithm of that key: ES256 for a key on P-256, ML-DSA-44-Ed25519 for the
 * 1344 bytes of a composite one. A signature that names another is not.
 */
export async function verifies(key: CryptoKey | Bytes, message: SignMessage, signature: Signature): Promise<boolean> {

    const data = toBeSigned(message.protected, signature.protected, message.payload);

    if (key instanceof Uint8Array)
        return signature.alg === MLDSA44_ED25519 && compositeVerify(key, data, signature.value);

    if (signature.alg !== ES256)
        return false;

    return subtle.verify({ name: 'ECDSA', hash: 'SHA-256' }, key, signature.value, data);

}


/** Base64url, as a JWK writes x and y, to bytes. */
function fromBase64URL(text: string): Bytes {
    const base64 = text.replace(/-/g, '+').replace(/_/g, '/') + '='.repeat((4 - text.length % 4) % 4);
    return Uint8Array.from(atob(base64), c => c.charCodeAt(0));
}

/** Bytes as hex, upper case, as the EMSP writes ids and fingerprints. */
export function toHex(bytes: Bytes): string {
    return [ ...bytes ].map(b => b.toString(16).padStart(2, '0')).join('').toUpperCase();
}
