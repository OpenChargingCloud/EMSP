/**
 * The roots of the CPOs drawn, in a document of happy-dom, against a stand-in
 * EMSP: the roots handed out by CPO and those that are over apart, a root
 * told goes out upper case and empties the form, one forgotten goes from the
 * list while a root half typed and its focus stay, and whoever may only look
 * is shown no form.
 */

import { asked, field, open, submit, until, type Asked } from '../../test/controller.ts';

import { strict as assert }  from 'node:assert';
import { describe, it }      from 'node:test';

import type { OperatorRoot, Operators } from '../api/client.ts';

const { operatorRootsPage } = await import('./operatorRoots.ts');


function aRoot(name: string, notAfter = '2036-12-01T00:00:00Z'): OperatorRoot {
    return { kid: name.padEnd(64, '0'), subject: `CN=${name} Root, O=${name}, C=DE`, notAfter,
             pem: `-----BEGIN CERTIFICATE-----\n${name}\n-----END CERTIFICATE-----\n` };
}

let held: Operators;

function emsp({ method, path, body }: Asked): unknown {

    if (path === '/tickets/operators' && method === 'GET')
        return held;

    if (path === '/tickets/operators' && method === 'POST') {
        const { cpo } = body as { cpo: string; pem: string };
        held = { ...held, operators: [ ...held.operators, { cpo, roots: [ aRoot('CCC') ] } ], message: `The root of ${cpo} is handed out.` };
        return held;
    }

    const one = /^\/tickets\/operators\/([^/]+)\/roots\/([^/]+)$/.exec(path);

    if (one && method === 'DELETE') {
        const cpo = decodeURIComponent(one[1]!);
        held = { ...held, operators: held.operators.filter(entry => entry.cpo !== cpo), message: `The root of ${cpo} is no longer handed out.` };
        return held;
    }

    return undefined;

}

async function opened(permissions = [ 'partners:read', 'partners:edit' ]): Promise<HTMLElement> {

    held = { operators: [ { cpo: 'DE*AAA', roots: [ aRoot('AAA') ] }, { cpo: 'DE*BBB', roots: [ aRoot('BBB') ] } ],
             over:      [ { cpo: 'DE*OLD', roots: [ aRoot('OLD', '2026-01-01T00:00:00Z') ] } ] };

    return open(operatorRootsPage, '/configuration/ocpi/roots', permissions,
                emsp, root => root.querySelector('#root-list table') !== null);

}

const forgetOf = (root: HTMLElement, cpo: string) => root.querySelector<HTMLButtonElement>(`#root-list .root-remove[data-cpo="${cpo}"]`);


describe('the roots of the CPOs', () => {

    it('are drawn by CPO, and those that are over apart', async () => {

        const root = await opened();

        assert.ok(forgetOf(root, 'DE*AAA'), 'a root handed out is not drawn');
        assert.ok(forgetOf(root, 'DE*BBB'), 'a root handed out is not drawn');
        assert.equal(forgetOf(root, 'DE*OLD'), null, 'a root that is over is drawn as handed out');
        assert.match(root.querySelector('#root-over')!.textContent!, /DE\*OLD/);

    });

    it('go out upper case once told, and the form is emptied', async () => {

        const root = await opened();

        field(root, '#root-form', 'cpo').value = 'de*ccc';
        field(root, '#root-form', 'pem').value = '-----BEGIN CERTIFICATE-----\nCCC\n-----END CERTIFICATE-----';

        submit(root, '#root-form');

        await until(() => forgetOf(root, 'DE*CCC') !== null, 'the root told was not drawn');

        assert.deepEqual(asked.find(one => one.method === 'POST')?.body,
                         { cpo: 'DE*CCC', pem: '-----BEGIN CERTIFICATE-----\nCCC\n-----END CERTIFICATE-----' });
        assert.match(root.querySelector('#root-news')!.textContent!, /handed out/);
        assert.equal(field(root, '#root-form', 'cpo').value, '', 'the root told is still in the form');

    });

    it('go once forgotten, while a root half typed and its focus stay', async () => {

        const root  = await opened();
        const cpo   = field(root, '#root-form', 'cpo');

        cpo.value = 'DE*CCC';
        cpo.focus();

        forgetOf(root, 'DE*AAA')!.click();

        await until(() => forgetOf(root, 'DE*AAA') === null, 'the root forgotten was still drawn');

        assert.equal(asked.find(one => one.method === 'DELETE')?.path, `/tickets/operators/DE*AAA/roots/${'AAA'.padEnd(64, '0')}`);
        assert.ok(field(root, '#root-form', 'cpo') === cpo, 'the field was made anew');
        assert.equal(cpo.value, 'DE*CCC');
        assert.ok(document.activeElement === cpo, 'the focus went');
        assert.match(root.querySelector('#root-news')!.textContent!, /no longer handed out/);

    });

    it('are only looked at by whoever may not change them', async () => {

        const root = await opened([ 'partners:read' ]);

        assert.equal(root.querySelector('#root-form'), null, 'the form is shown to whoever may not tell a root');
        assert.equal(forgetOf(root, 'DE*AAA')!.disabled, true, 'Forget is offered to whoever may not forget');

    });

});
