/**
 * The drivers' accounts drawn, in a document of happy-dom, against a stand-in
 * EMSP: whoever manages the tokens sees how many wait and lets one in,
 * suspends one with a reason for its driver - and nobody where the question was
 * cancelled, and never their own account -, and sets an account's limits,
 * where an emptied field is not said rather than 0, and its conditions, where
 * an emptied field is not asked and AC or DC alone is taken as it is chosen.
 */

import { asked, field, open, refused, submit, until, type Asked } from '../../test/controller.ts';

import { strict as assert }  from 'node:assert';
import { describe, it }      from 'node:test';

import type { Driver, DriverAccountState, Drivers, TicketConditions, TicketLimits } from '../api/client.ts';

const { driversPage } = await import('./drivers.ts');


const defaults: TicketLimits = { maxKWh: 20, maxValidityDays: 30 };
const asks:     TicketConditions = { countries: [ 'DE' ] };

function aDriver(id: string, state: DriverAccountState): Driver {
    return { id, email: `${id}@example.org`, createdAt: '2026-12-01T10:00:00Z', state, since: '2026-12-01T10:00:00Z',
             decidedBy: null, reason: null, cards: 0, cardsWaiting: 0, accountKeys: 0, tickets: 0,
             ownLimits: null, limits: defaults, ownConditions: null, conditions: asks };
}

let held: Drivers;

/** Refuses every limit, where told to. */
let refuseLimits = false;

function changed(id: string, more: Partial<Driver>): Drivers {
    const drivers = held.drivers.map(driver => driver.id === id ? { ...driver, ...more } : driver);
    return { ...held, drivers, waiting: drivers.filter(driver => driver.state === 'pending').length };
}

function emsp({ method, path, body }: Asked): unknown {

    if (path === '/drivers' && method === 'GET')
        return held;

    const one = /^\/drivers\/([^/]+)\/(activate|suspend|limits|conditions)$/.exec(path);

    if (one && method === 'POST') {

        const [ , id, how ] = one;

        if (how === 'limits') {

            if (refuseLimits)
                return refused(400, '\'limits.maxKWh\' must be more than 0 and at most 1000.');

            const own = Object.fromEntries(Object.entries(body as object).filter(([ , value ]) => value !== null)) as TicketLimits;

            held = changed(id!, { ownLimits: Object.keys(own).length === 0 ? null : own, limits: { ...defaults, ...own } });

        }
        else if (how === 'conditions') {

            const own = Object.fromEntries(Object.entries(body as object).filter(([ , value ]) => value !== null)) as TicketConditions;

            held = changed(id!, { ownConditions: Object.keys(own).length === 0 ? null : own, conditions: { ...asks, ...own } });

        }
        else
            held = changed(id!, how === 'activate'
                                    ? { state: 'active',    reason: null }
                                    : { state: 'suspended', reason: (body as { reason?: string }).reason ?? null });

        return { message: 'done', drivers: held };

    }

    return undefined;

}

async function opened(drivers: Driver[]): Promise<HTMLElement> {

    held         = { approveDrivers: true, limits: defaults, conditions: asks, waiting: drivers.filter(driver => driver.state === 'pending').length, drivers };
    refuseLimits = false;

    return open(driversPage, '/drivers', [ 'tokens:read', 'tokens:edit' ], emsp, root => root.querySelector('#driver-list h2') !== null);

}

const rowOf    = (root: HTMLElement, id: string) => root.querySelector<HTMLTableRowElement>(`#driver-list tr[data-id="${id}"]`);
const buttonOf = (root: HTMLElement, id: string, what: string) => rowOf(root, id)?.querySelector<HTMLButtonElement>(`.driver-${what}`) ?? null;


describe('the drivers\' accounts', () => {

    it('say how many wait, and let one in', async () => {

        const root = await opened([ aDriver('carol', 'pending'), aDriver('bobby', 'active') ]);

        assert.match(root.querySelector('#drivers-waiting')!.textContent!, /One account waits/);
        assert.match(root.querySelector('#drivers-approve')!.textContent!, /waits to be let in here/);
        assert.match(root.querySelector('#drivers-approve')!.textContent!, /20 kWh, 30 days of validity/);
        assert.equal(buttonOf(root, 'bobby', 'activate'), null, 'an account let in was offered to be let in');

        buttonOf(root, 'carol', 'activate')!.click();

        await until(() => rowOf(root, 'carol')!.querySelector('.badge')!.textContent === 'let in', 'the account was not let in');

        assert.ok(asked.some(one => one.method === 'POST' && one.path === '/drivers/carol/activate'));
        assert.equal(root.querySelector('#drivers-waiting'), null, 'still said to wait');

    });

    it('suspend one with a reason for its driver, and nobody where the question was cancelled', async () => {

        const root = await opened([ aDriver('bobby', 'active') ]);

        window.prompt = () => null;
        buttonOf(root, 'bobby', 'suspend')!.click();
        await new Promise(resolve => setTimeout(resolve, 20));

        assert.equal(asked.filter(one => one.method === 'POST').length, 0, 'suspended although the question was cancelled');

        window.prompt = () => 'Card lost twice.';
        buttonOf(root, 'bobby', 'suspend')!.click();

        await until(() => rowOf(root, 'bobby')!.querySelector('.driver-reason') !== null, 'the reason was not shown');

        assert.deepEqual(asked.find(one => one.method === 'POST')!.body, { reason: 'Card lost twice.' });
        assert.equal(rowOf(root, 'bobby')!.querySelector('.driver-reason')!.textContent, 'Card lost twice.');
        assert.ok(buttonOf(root, 'bobby', 'activate'), 'a suspended account was not offered to be let in again');
        assert.equal(buttonOf(root, 'bobby', 'suspend'), null);

    });

    it('offer nobody to suspend their own account', async () => {

        const root = await opened([ aDriver('alice', 'active'), aDriver('bobby', 'active') ]);

        assert.equal(buttonOf(root, 'alice', 'suspend'), null, 'whoever is signed in was offered to suspend themselves');
        assert.ok(buttonOf(root, 'bobby', 'suspend'));

    });

    it('set an account\'s limits, an emptied field not said', async () => {

        const root = await opened([ aDriver('bobby', 'active') ]);

        buttonOf(root, 'bobby', 'limit')!.click();

        await until(() => root.querySelector('#limits-form') !== null, 'the limits were not offered');

        assert.equal(field(root, '#limits-form', 'maxKWh').placeholder, '20');

        field(root, '#limits-form', 'maxKWh').value = '15';
        submit(root, '#limits-form');

        await until(() => root.querySelector('#limits-form') === null, 'the limits were not saved');

        assert.deepEqual(asked.find(one => one.method === 'POST')!.body,
                         { maxKW: null, maxKWh: 15, maxMinutes: null, maxValidityDays: null, maxOpenTickets: null });

        assert.deepEqual(asked.find(one => one.method === 'POST' && one.path === '/drivers/bobby/conditions')!.body,
                         { current: null, countries: null, cpos: null, evses: null },
                         'the conditions left empty were said as something');

        assert.match(rowOf(root, 'bobby')!.querySelector('.driver-limits')!.textContent!, /15 kWh/);
        assert.match(rowOf(root, 'bobby')!.querySelector('.driver-limits')!.textContent!, /its own/);

    });

    it('set an account\'s conditions, a list written loosely taken as one', async () => {

        const root = await opened([ aDriver('bobby', 'active') ]);

        assert.match(root.querySelector('#drivers-approve')!.textContent!, /in DE/);

        buttonOf(root, 'bobby', 'limit')!.click();
        await until(() => root.querySelector('#limits-form') !== null, 'the conditions were not offered');

        assert.equal(field(root, '#limits-form', 'countries').placeholder, 'DE');

        const current = root.querySelector<HTMLSelectElement>('#limits-form select[name="current"]')!;
        current.value = 'DC';

        field(root, '#limits-form', 'countries').value = 'de at, DE';
        field(root, '#limits-form', 'cpos').value      = 'de*gef';
        submit(root, '#limits-form');

        await until(() => root.querySelector('#limits-form') === null, 'the conditions were not saved');

        assert.deepEqual(asked.find(one => one.method === 'POST' && one.path === '/drivers/bobby/conditions')!.body,
                         { current: 'DC', countries: [ 'DE', 'AT' ], cpos: [ 'DE*GEF' ], evses: null });

        const shown = rowOf(root, 'bobby')!.querySelector('.driver-conditions')!.textContent!;

        assert.match(shown, /DC/);
        assert.match(shown, /DE, AT/);
        assert.match(shown, /its own/);

    });

    it('say why the EMSP refused the limits, and keep what was typed', async () => {

        const root = await opened([ aDriver('bobby', 'active') ]);

        buttonOf(root, 'bobby', 'limit')!.click();
        await until(() => root.querySelector('#limits-form') !== null, 'the limits were not offered');

        refuseLimits = true;

        field(root, '#limits-form', 'maxKWh').value = '5000';
        submit(root, '#limits-form');

        await until(() => root.querySelector('#limits-error')!.textContent !== '', 'the refusal was not said');

        assert.match(root.querySelector('#limits-error')!.textContent!, /at most 1000/);
        assert.equal(field(root, '#limits-form', 'maxKWh').value, '5000');

    });

});
