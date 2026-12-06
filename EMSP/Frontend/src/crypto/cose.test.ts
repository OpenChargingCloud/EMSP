/**
 * A ticket request as the browser makes one: a COSE_Sign tagged 98, its
 * payload the ticket - its id, the EMSP, its key as a COSE_Key, from when
 * until when, its limits and conditions, in version 3 - and two ES256
 * signatures over it, the ticket key's
 * named "ticket" and the account key's named by its certificate, each
 * verified here with WebCrypto as the EMSP verifies them. And a key file
 * written and opened again, and not opened with another password.
 */

import { strict as assert }  from 'node:assert';
import { describe, it }      from 'node:test';

import { createHash }        from 'node:crypto';

import { decode, type CBORMap } from './cbor.ts';
import { decodeSign, generateTicketKey, newTicketId, TICKET_KEY_ID, ticketPayload, ticketRequest, verifies, type TicketConditions } from './cose.ts';
import { encryptedPrivateKeyPEM, openEncryptedPrivateKey } from './pkcs.ts';
import { compositeKeyPair } from './composite.ts';

const subtle = globalThis.crypto.subtle;


describe('a ticket request', () => {

    it('is the ticket, signed by its own key and by the account key', async () => {

        const ticketKey   = await generateTicketKey();
        const accountKey  = await subtle.generateKey({ name: 'ECDSA', namedCurve: 'P-256' }, true, [ 'sign', 'verify' ]);
        const accountId   = new Uint8Array(32).fill(7);
        const id          = newTicketId();

        const payload     = await ticketPayload({
                                id, emsp: 'DE*GDF', publicKey: ticketKey.publicKey,
                                notBefore: new Date('2026-10-09T10:00:00Z'), notAfter: new Date('2026-10-10T10:00:00Z'),
                                maxKW: 22, maxMinutes: 120, maxKWh: 40.5
                            });

        const request     = await ticketRequest(payload, ticketKey.privateKey, accountKey.privateKey, accountId);
        const message     = decodeSign(request);
        const ticket      = decode(message.payload) as CBORMap;
        const key         = ticket.get('key') as CBORMap;
        const jwk         = await subtle.exportKey('jwk', ticketKey.publicKey);

        assert.equal(request[0], 0xd8);
        assert.equal(request[1], 98, 'not tagged as a COSE_Sign');
        assert.equal(ticket.get('typ'),  'ChargingTicket');
        assert.equal(ticket.get('v'),    3);
        assert.deepEqual(ticket.get('id'), id);
        assert.equal(ticket.get('emsp'), 'DE*GDF');
        assert.equal(ticket.get('nbf'),  Date.parse('2026-10-09T10:00:00Z') / 1000);
        assert.equal(ticket.get('exp'),  Date.parse('2026-10-10T10:00:00Z') / 1000);
        assert.deepEqual(ticket.get('limits'), new Map<string, number>([ [ 'kW', 22 ], [ 'minutes', 120 ], [ 'kWh', 40.5 ] ]));
        assert.equal(key.get(1), 2);
        assert.equal(key.get(-1), 1);
        assert.equal(Buffer.from(key.get(-2) as Uint8Array).toString('base64url'), jwk.x);
        assert.equal(Buffer.from(key.get(-3) as Uint8Array).toString('base64url'), jwk.y);

        assert.equal(message.signatures.length, 2);
        assert.deepEqual(message.signatures[0]!.kid, TICKET_KEY_ID);
        assert.deepEqual(message.signatures[1]!.kid, accountId);
        assert.ok(await verifies(ticketKey.publicKey,  message, message.signatures[0]!), 'the ticket key\'s signature does not verify');
        assert.ok(await verifies(accountKey.publicKey, message, message.signatures[1]!), 'the account key\'s signature does not verify');
        assert.ok(!(await verifies(accountKey.publicKey, message, message.signatures[0]!)), 'a signature verifies with the wrong key');

    });

    it('leaves out the limits it is not given', async () => {

        const ticketKey = await generateTicketKey();
        const payload   = await ticketPayload({ id: newTicketId(), emsp: 'DE*GDF', publicKey: ticketKey.publicKey,
                                                notBefore: new Date(), notAfter: new Date(Date.now() + 3_600_000) });

        assert.equal((decode(payload) as CBORMap).has('limits'), false);
        assert.equal((decode(payload) as CBORMap).has('conditions'), false);

    });

    it('carries its conditions, and leaves out an empty list', async () => {

        const ticketKey  = await generateTicketKey();
        const payload    = await ticketPayload({ id: newTicketId(), emsp: 'DE*GDF', publicKey: ticketKey.publicKey,
                                                 notBefore: new Date(), notAfter: new Date(Date.now() + 3_600_000),
                                                 conditions: { current: 'DC', countries: [ 'DE' ], cpos: [] } });
        const conditions = (decode(payload) as CBORMap).get('conditions') as CBORMap;

        assert.equal(conditions.get('current'), 'DC');
        assert.deepEqual(conditions.get('countries'), [ 'DE' ]);
        assert.equal(conditions.has('cpos'), false);

    });

});


/**
 * The test vectors of the ticket format, version 2: the payloads of one key -
 * the P-256 test key of RFC 6979, A.2.5, public test values only - written
 * byte for byte as the EMSP writes them (EMSPTests: TicketVectorTests), the
 * paper ChargingTickets says them, and an app has to.
 */
const vectorKey = {
    kty: 'EC', crv: 'P-256',
    x:   Buffer.from('60FED4BA255A9D31C961EB74C6356D68C049B8923B61FA6CE669622E60F29FB6', 'hex').toString('base64url'),
    y:   Buffer.from('7903FE1008B8BC99A41AE9E95628BC64F2F1B20C2D7E9F5177A3C294D4462299', 'hex').toString('base64url')
};

const vectors: Array<{ name: string; conditions?: TicketConditions; maxKW?: number; maxKWh?: number; maxMinutes?: number; hex: string; sha256: string }> = [
    { name: 'without limits or conditions',
      hex:    'A761760262696450000102030405060708090A0B0C0D0E0F636578701A6B402700636B6579A40102200121582060FED4' +
                       'BA255A9D31C961EB74C6356D68C049B8923B61FA6CE669622E60F29FB62258207903FE1008B8BC99A41AE9E95628BC64' +
                       'F2F1B20C2D7E9F5177A3C294D4462299636E62661A6B36EC80637479706E4368617267696E675469636B657464656D73' +
                       '706644452A474446',
      sha256: '8C43BA2F9C03CB50A45592A4869AE7CB7B64B915355E2AF7A3FB05B965E85AD0' },
    { name: 'with limits',
      maxKWh: 20, maxMinutes: 120,
      hex:    'A861760262696450000102030405060708090A0B0C0D0E0F636578701A6B402700636B6579A40102200121582060FED4' +
                       'BA255A9D31C961EB74C6356D68C049B8923B61FA6CE669622E60F29FB62258207903FE1008B8BC99A41AE9E95628BC64' +
                       'F2F1B20C2D7E9F5177A3C294D4462299636E62661A6B36EC80637479706E4368617267696E675469636B657464656D73' +
                       '706644452A474446666C696D697473A2636B576814676D696E757465731878',
      sha256: '535775F9B99883666FA05F1071AE815CF180F791EF2AC954FB1A10BA0F109042' },
    { name: 'with limits and every condition',
      maxKW: 11.5, maxKWh: 20, maxMinutes: 120,
      conditions: { current: 'AC', countries: [ 'DE', 'AT' ], cpos: [ 'DE*GEF' ], evses: [ 'DE*GEF*E2*1', 'DE*GEF*E2*2' ] },
      hex:    'A961760262696450000102030405060708090A0B0C0D0E0F636578701A6B402700636B6579A40102200121582060FED4' +
                       'BA255A9D31C961EB74C6356D68C049B8923B61FA6CE669622E60F29FB62258207903FE1008B8BC99A41AE9E95628BC64' +
                       'F2F1B20C2D7E9F5177A3C294D4462299636E62661A6B36EC80637479706E4368617267696E675469636B657464656D73' +
                       '706644452A474446666C696D697473A3626B57F949C0636B576814676D696E7574657318786A636F6E646974696F6E73' +
                       'A46463706F73816644452A474546656576736573826B44452A4745462A45322A316B44452A4745462A45322A32676375' +
                       '7272656E7462414369636F756E747269657382624445624154',
      sha256: '6FDC61CCC027A0AC7B81078C55E9B7033D9A753D0998594B66FDCC02F41CDED7' }
];

describe('the test vectors of the ticket format', () => {

    for (const vector of vectors)
        it(`are written byte for byte: ${vector.name}`, async () => {

            const publicKey = await subtle.importKey('jwk', vectorKey, { name: 'ECDSA', namedCurve: 'P-256' }, true, [ 'verify' ]);
            const payload   = await ticketPayload({
                                  id:         Uint8Array.from({ length: 16 }, (_, i) => i),
                                  emsp:       'DE*GDF',
                                  publicKey,
                                  notBefore:  new Date('2027-01-01T00:00:00Z'),
                                  notAfter:   new Date('2027-01-08T00:00:00Z'),
                                  version:    2,
                                  ...(vector.maxKW      !== undefined ? { maxKW:      vector.maxKW }      : {}),
                                  ...(vector.maxKWh     !== undefined ? { maxKWh:     vector.maxKWh }     : {}),
                                  ...(vector.maxMinutes !== undefined ? { maxMinutes: vector.maxMinutes } : {}),
                                  ...(vector.conditions !== undefined ? { conditions: vector.conditions } : {})
                              });

            assert.equal(Buffer.from(payload).toString('hex').toUpperCase(), vector.hex);
            assert.equal(createHash('sha256').update(payload).digest('hex').toUpperCase(), vector.sha256);

        });

    it('are written byte for byte: version 3, of the composite key of 64 zero bytes', async () => {

        const key      = compositeKeyPair(new Uint8Array(64)).publicKey;
        const third    = vectors[2]!;
        const payload  = await ticketPayload({
                             id:         Uint8Array.from({ length: 16 }, (_, i) => i),
                             emsp:       'DE*GDF',
                             publicKey:  key,
                             notBefore:  new Date('2027-01-01T00:00:00Z'),
                             notAfter:   new Date('2027-01-08T00:00:00Z'),
                             maxKW:      11.5,
                             maxKWh:     20,
                             maxMinutes: 120,
                             conditions: third.conditions!
                         });
        const hex      = Buffer.from(payload).toString('hex').toUpperCase();

        assert.equal(createHash('sha256').update(key).digest('hex').toUpperCase(), 'B930F85DD9BE4A043A2886286E6DEC21CBDD88F8E9D9AA57075F2B7C8C08AD32');
        assert.equal(payload.length, 1544);
        assert.ok(hex.startsWith('A961760362696450000102030405060708090A0B0C0D0E0F636578701A6B402700636B6579A3010703383920590540' +
                                 Buffer.from(key).toString('hex').toUpperCase()));
        assert.ok(hex.endsWith(third.hex.slice(third.hex.indexOf('636E6266'))));
        assert.equal(createHash('sha256').update(payload).digest('hex').toUpperCase(), '421C802B2D93F9D47388BC15648F350CD2490BEC0FD54FD892410030369B64D3');

    });

});


describe('a key file', () => {

    it('opens with its password, and the key in it signs as the key that was saved', async () => {

        const pair    = await subtle.generateKey({ name: 'ECDSA', namedCurve: 'P-256' }, true, [ 'sign', 'verify' ]);
        const pem     = await encryptedPrivateKeyPEM(pair.privateKey, 'test-only-key-file');
        const opened  = await openEncryptedPrivateKey(pem, 'test-only-key-file');
        const data    = new TextEncoder().encode('a ticket');
        const signed  = await subtle.sign({ name: 'ECDSA', hash: 'SHA-256' }, opened, data);

        assert.match(pem, /^-----BEGIN ENCRYPTED PRIVATE KEY-----/);
        assert.ok(await subtle.verify({ name: 'ECDSA', hash: 'SHA-256' }, pair.publicKey, signed, data));

    });

    it('says so where the password is another', async () => {

        const pair = await subtle.generateKey({ name: 'ECDSA', namedCurve: 'P-256' }, true, [ 'sign', 'verify' ]);
        const pem  = await encryptedPrivateKeyPEM(pair.privateKey, 'test-only-key-file');

        await assert.rejects(openEncryptedPrivateKey(pem, 'test-only-other'), /password does not open the key/);

    });

});
