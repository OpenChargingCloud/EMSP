// ML-DSA-44 and Ed25519 as one signature algorithm: the composite of
// RFC 10073 (id-MLDSA44-Ed25519-SHA512, 1.3.6.1.5.5.7.6.39), which is COSE
// algorithm -58 in draft-ietf-jose-pq-composite-sigs - a signature a quantum
// computer has to break twice, once for each half.
//
//   M'          = Prefix || Label || len(ctx) || ctx || SHA-512(M)
//   signature   = ML-DSA-44.Sign(M', ctx = Label) || Ed25519.Sign(M')
//   public key  = ML-DSA-44 public key (1312) || Ed25519 public key (32)
//   private key = ML-DSA-44 seed (32)         || Ed25519 private key (32)
//
// ML-DSA and Ed25519 are noble's (@noble/post-quantum, @noble/curves), as
// WebCrypto has neither everywhere; the composite around them is this file,
// written as Styx's CompositeMLDsa.cs is and checked against the same
// vectors of the RFC.

import { ed25519 } from '@noble/curves/ed25519.js';
import { sha512 } from '@noble/hashes/sha2.js';
import { ml_dsa44 } from '@noble/post-quantum/ml-dsa.js';

import type { Bytes } from './pkcs';


/** The COSE algorithm: ML-DSA-44-Ed25519, requested and not yet registered. */
export const MLDSA44_ED25519 = -58;

/** Its object identifier in X.509 [RFC 10073]. */
export const MLDSA44_ED25519_OID = '1.3.6.1.5.5.7.6.39';

export const PUBLIC_KEY_SIZE   = 1312 + 32;
export const PRIVATE_KEY_SIZE  = 32 + 32;
export const SIGNATURE_SIZE    = 2420 + 64;

const PREFIX  = new TextEncoder().encode('CompositeAlgorithmSignatures2025');
const LABEL   = new TextEncoder().encode('COMPSIG-MLDSA44-Ed25519-SHA512');


/** A composite key pair: its private key, and the public key it makes. */
export interface CompositeKeyPair {
    privateKey:  Bytes;
    publicKey:   Bytes;
}

/** A fresh composite key pair, of 64 random bytes. */
export function generateCompositeKey(): CompositeKeyPair {
    return compositeKeyPair(globalThis.crypto.getRandomValues(new Uint8Array(PRIVATE_KEY_SIZE)));
}

/** The key pair of a composite private key: the ML-DSA seed and the Ed25519 private key. */
export function compositeKeyPair(privateKey: Bytes): CompositeKeyPair {

    if (privateKey.length !== PRIVATE_KEY_SIZE)
        throw new RangeError(`A private key of ML-DSA-44-Ed25519 is ${PRIVATE_KEY_SIZE} bytes, not ${privateKey.length}.`);

    const mldsa  = ml_dsa44.keygen(privateKey.slice(0, 32));
    const ed     = ed25519.getPublicKey(privateKey.slice(32));

    return {
        privateKey:  new Uint8Array(privateKey),
        publicKey:   concat(mldsa.publicKey, ed)
    };

}

/** M' of a message and a context: what both halves sign [RFC 10073, Section 4.2]. */
export function messageRepresentative(message: Bytes, context: Bytes = new Uint8Array(0)): Bytes {

    if (context.length > 255)
        throw new RangeError('A context is 255 bytes at the most.');

    return concat(PREFIX, LABEL, Uint8Array.of(context.length), context, sha512(message));

}

/** A composite signature of a message, of 2484 bytes - hedged, as ML-DSA signs by default. */
export function compositeSign(privateKey: Bytes, message: Bytes, context?: Bytes): Bytes {

    if (privateKey.length !== PRIVATE_KEY_SIZE)
        throw new RangeError(`A private key of ML-DSA-44-Ed25519 is ${PRIVATE_KEY_SIZE} bytes, not ${privateKey.length}.`);

    const representative  = messageRepresentative(message, context);
    const mldsa           = ml_dsa44.keygen(privateKey.slice(0, 32));

    return concat(
               ml_dsa44.sign(representative, mldsa.secretKey, { context: LABEL }),
               ed25519.sign(representative, privateKey.slice(32))
           );

}

/** Whether a composite signature is the given public key's, over the message: both halves of it. */
export function compositeVerify(publicKey: Bytes, message: Bytes, signature: Bytes, context?: Bytes): boolean {

    if (publicKey.length !== PUBLIC_KEY_SIZE || signature.length !== SIGNATURE_SIZE)
        return false;

    const representative = messageRepresentative(message, context);

    try {
        return ml_dsa44.verify(signature.slice(0, 2420), representative, publicKey.slice(0, 1312), { context: LABEL }) &&
               ed25519. verify(signature.slice(2420),    representative, publicKey.slice(1312), { zip215: false });
    }
    catch {
        return false;
    }

}

function concat(...parts: Uint8Array[]): Bytes {
    const result = new Uint8Array(parts.reduce((sum, part) => sum + part.length, 0));
    let at = 0;
    for (const part of parts) {
        result.set(part, at);
        at += part.length;
    }
    return result;
}
