import { api, type Driver, type DriverChange, type Drivers, type TicketConditions, type TicketLimits } from '../api/client';
import { auth } from '../auth';
import { conditionsText, limitsText, listOf } from '../limits';
import { toTheMinute } from '../time';
import type { Page } from '@node/router';
import { reloadButton, shell } from '@node/shell';
import { errorMessage, field, formatTimestamp, numberField } from '@node/ui';
import { anyFormTypedSinceDrawn, unsaved } from '@node/unsaved';
import { html, nothing, render, type TemplateResult } from '@node/view';

/**
 * The drivers' accounts, for whoever may manage the tokens: who waits to be
 * let in, who charges, who is suspended - and the limits a driver's charging
 * tickets are held to.
 *
 * Where the configuration says so - contracts.approveDrivers - an account that
 * signs up waits until it is let in here, and may ask for nothing until then.
 * Suspending an account blocks its cards and takes its open tickets back;
 * letting it in again lets the cards charge again, and leaves the tickets
 * taken back.
 */
export const driversPage: Page = {

    title: 'Drivers',

    render({ root }) {

        const content = shell(root, {
            active:    '/drivers',
            title:     'Drivers',
            subtitle:  'The drivers\' accounts: let them in, suspend them, and say what their tickets may promise.',
            actions:   reloadButton(() => reload())
        });

        render(content, html`<div class="loading">Loading ...</div>`);

        let cancelled = false;
        let store: Drivers | null = null;

        /** The account whose limits are being set, or null. */
        let limiting: string | null = null;


        function draw(): void {

            if (store === null)
                return;

            const driver = limiting === null ? undefined : store.drivers.find(one => one.id === limiting);

            render(content, html`
                <div class="cards">
                    <section class="card wide" id="driver-list">${list(store)}</section>
                    ${driver ? limitsForm(driver, store.limits, store.conditions ?? {}) : nothing}
                </div>
            `);

        }


        function list(drivers: Drivers): TemplateResult {

            return html`

                <h2><i class="fa-solid fa-users"></i> Every driver</h2>

                <p class="hint" id="drivers-approve">
                    ${drivers.approveDrivers
                          ? 'An account that signs up waits to be let in here, and may ask for nothing until then.'
                          : 'An account that signs up is let in at once. Set contracts.approveDrivers in the configuration to let each in by hand.'}
                    Their tickets are held to ${limitsText(drivers.limits)}, where an account has no limits of its own,
                    and have to say where they are used: ${conditionsText(drivers.conditions)}.
                </p>

                ${drivers.waiting > 0 ? html`
                    <div class="notice warn" id="drivers-waiting">
                        ${drivers.waiting === 1 ? 'One account waits' : `${drivers.waiting} accounts wait`} to be let in.
                    </div>
                ` : nothing}

                ${drivers.drivers.length === 0
                      ? html`<p class="muted">No driver signed up yet.</p>`
                      : html`
                          <div class="table-scroll">
                              <table class="table">
                                  <thead>
                                      <tr>
                                          <th>Driver</th>
                                          <th>State</th>
                                          <th>Holds</th>
                                          <th>Ticket limits</th>
                                          <th></th>
                                      </tr>
                                  </thead>
                                  <tbody>
                                      ${drivers.drivers.map(row)}
                                  </tbody>
                              </table>
                          </div>
                      `}

            `;

        }


        function row(driver: Driver): TemplateResult {

            const me = driver.id.toLowerCase() === (auth.user?.username ?? '').toLowerCase();

            return html`
                <tr data-id="${driver.id}" class="${driver.state === 'suspended' ? 'dimmed' : ''}">
                    <td>
                        ${driver.id}
                        <div class="small muted">${driver.email}</div>
                    </td>
                    <td>
                        <span class="badge ${badgeOf(driver)}">${wordFor(driver)}</span>
                        ${driver.since ? html`<div class="small muted">since ${formatTimestamp(driver.since, toTheMinute)}</div>` : nothing}
                        ${driver.state === 'suspended' && driver.reason ? html`<div class="small muted driver-reason">${driver.reason}</div>` : nothing}
                    </td>
                    <td class="small">
                        ${driver.cards} ${driver.cards === 1 ? 'card' : 'cards'}${driver.cardsWaiting > 0 ? html`, <span class="driver-cards-waiting">${driver.cardsWaiting} waiting</span>` : nothing}<br />
                        ${driver.accountKeys} account ${driver.accountKeys === 1 ? 'key' : 'keys'}, ${driver.tickets} open ${driver.tickets === 1 ? 'ticket' : 'tickets'}
                    </td>
                    <td class="small driver-limits">
                        ${limitsText(driver.limits)}
                        ${driver.ownLimits ? html`<div class="muted">its own</div>` : nothing}
                        <div class="driver-conditions">${conditionsText(driver.conditions)}${driver.ownConditions ? html` <span class="muted">(its own)</span>` : nothing}</div>
                    </td>
                    <td class="right">
                        ${driver.state !== 'active' ? html`
                            <button type="button" class="btn small primary driver-activate" @click=${() => void change(driver, 'activate')}>Let in</button>
                        ` : nothing}
                        ${driver.state !== 'suspended' && !me ? html`
                            <button type="button" class="btn small danger driver-suspend"   @click=${() => void change(driver, 'suspend')}>Suspend</button>
                        ` : nothing}
                        <button type="button" class="btn small driver-limit" @click=${() => openLimits(driver)}>Limits</button>
                    </td>
                </tr>
            `;

        }


        function limitsForm(driver: Driver, defaults: TicketLimits, defaultConditions: TicketConditions): TemplateResult {

            const own     = driver.ownLimits ?? {};
            const owned   = driver.ownConditions ?? {};

            return html`
                <section class="card wide" data-for="${driver.id}">

                    <h2><i class="fa-solid fa-gauge"></i> The limits of ${driver.id}'s tickets</h2>

                    <p class="hint">
                        What a ticket of this account may promise at the most. A field left empty takes this EMSP's:
                        ${limitsText(defaults)}.
                    </p>

                    <form id="limits-form" class="form-stack" @submit=${saveLimits}>

                        <div class="form-grid">
                            <label>Power, kW
                                <input type="number" name="maxKW" min="0" step="any" .value=${valueOf(own.maxKW)} placeholder="${valueOf(defaults.maxKW)}" />
                            </label>
                            <label>Energy, kWh
                                <input type="number" name="maxKWh" min="0" step="any" .value=${valueOf(own.maxKWh)} placeholder="${valueOf(defaults.maxKWh)}" />
                            </label>
                            <label>Minutes of a charge
                                <input type="number" name="maxMinutes" min="1" step="1" .value=${valueOf(own.maxMinutes)} placeholder="${valueOf(defaults.maxMinutes)}" />
                            </label>
                            <label>Days a ticket is good for
                                <input type="number" name="maxValidityDays" min="1" step="1" .value=${valueOf(own.maxValidityDays)} placeholder="${valueOf(defaults.maxValidityDays)}" />
                            </label>
                            <label>Open tickets at a time
                                <input type="number" name="maxOpenTickets" min="1" step="1" .value=${valueOf(own.maxOpenTickets)} placeholder="${valueOf(defaults.maxOpenTickets)}" />
                            </label>
                        </div>

                        <p class="hint">
                            Where a ticket of this account has to say it is used - and no more than that. A field left empty
                            takes what this EMSP asks of every ticket: ${conditionsText(defaultConditions)}.
                        </p>

                        <div class="form-grid">
                            <label>Current
                                <select name="current">
                                    <option value=""   ?selected=${owned.current === undefined}>${defaultConditions.current ? `this EMSP's: ${defaultConditions.current}` : 'AC or DC'}</option>
                                    <option value="AC" ?selected=${owned.current === 'AC'}>AC alone</option>
                                    <option value="DC" ?selected=${owned.current === 'DC'}>DC alone</option>
                                </select>
                            </label>
                            <label>Countries
                                <input type="text" name="countries" .value=${owned.countries?.join(', ') ?? ''} placeholder="${defaultConditions.countries?.join(', ') ?? 'any - or DE, AT'}" autocomplete="off" />
                            </label>
                            <label>CPOs
                                <input type="text" name="cpos" .value=${owned.cpos?.join(', ') ?? ''} placeholder="${defaultConditions.cpos?.join(', ') ?? 'any - or DE*GEF'}" autocomplete="off" />
                            </label>
                            <label>EVSEs
                                <input type="text" name="evses" .value=${owned.evses?.join(', ') ?? ''} placeholder="${defaultConditions.evses?.join(', ') ?? 'any'}" autocomplete="off" />
                            </label>
                        </div>

                        <div class="form-actions">
                            <button type="submit" class="btn primary">Save the limits and conditions</button>
                            <button type="button" class="btn" id="limits-close" @click=${close}>Close</button>
                            <span id="limits-error" class="form-error" role="alert"></span>
                        </div>

                    </form>

                </section>
            `;

        }


        /**
         * The limits of an account, in a form drawn anew for it: taken away
         * first, so that nothing typed for one account stays in another's -
         * asking first, where something was typed.
         */
        function openLimits(driver: Driver): void {

            if (!unsaved.mayBeLost())
                return;

            limiting = null;
            draw();

            limiting = driver.id;
            draw();

        }


        function close(): void {

            if (!unsaved.mayBeLost())
                return;

            limiting = null;
            draw();

        }


        function saveLimits(event: SubmitEvent): void {

            event.preventDefault();

            void putLimits(event.currentTarget as HTMLFormElement);

        }


        async function putLimits(form: HTMLFormElement): Promise<void> {

            const error = content.querySelector<HTMLElement>('#limits-error');

            if (error)
                error.textContent = '';

            if (limiting === null)
                return;

            // An emptied field is NaN, which goes as null: not said, this
            // EMSP's limit.
            const limits: TicketLimits = {
                maxKW:            numberField(form, 'maxKW'),
                maxKWh:           numberField(form, 'maxKWh'),
                maxMinutes:       numberField(form, 'maxMinutes'),
                maxValidityDays:  numberField(form, 'maxValidityDays'),
                maxOpenTickets:   numberField(form, 'maxOpenTickets')
            };

            // A field left empty goes as null, too: not asked, this EMSP's.
            const current     = field(form, 'current');
            const conditions  = {
                current:    current === 'AC' || current === 'DC' ? current : null,
                countries:  listOf(field(form, 'countries')) ?? null,
                cpos:       listOf(field(form, 'cpos'))      ?? null,
                evses:      listOf(field(form, 'evses'))     ?? null
            } as unknown as TicketConditions;

            try
            {

                await api.drivers.limits(limiting, limits);

                if (cancelled)
                    return;

                const answer = await api.drivers.conditions(limiting, conditions);

                if (cancelled)
                    return;

                form.reset();
                limiting = null;
                store    = answer.drivers;
                draw();

            }
            catch (problem)
            {
                if (!cancelled && error)
                    error.textContent = errorMessage(problem);
            }

        }


        async function change(driver: Driver, how: 'activate' | 'suspend'): Promise<void> {

            let reason = '';

            if (how === 'suspend') {

                const typed = window.prompt(`Suspend the account '${driver.id}'?\n\nIts cards are blocked and its open tickets taken back; letting it in again lets the cards charge again, not the tickets.\n\nWhy, in a few words for the driver (optional):`, '');

                if (typed === null)
                    return;

                reason = typed;

            }

            try
            {

                const answer: DriverChange = how === 'activate'
                                                 ? await api.drivers.activate(driver.id)
                                                 : await api.drivers.suspend (driver.id, reason);

                if (cancelled)
                    return;

                store = answer.drivers;
                draw();

            }
            catch (problem)
            {
                if (!cancelled)
                {
                    window.alert(errorMessage(problem));
                    void load();
                }
            }

        }


        async function load(): Promise<void> {

            try
            {
                const drivers = await api.drivers.get();

                if (cancelled)
                    return;

                store = drivers;
                draw();
            }
            catch (problem)
            {
                if (!cancelled)
                    render(content, html`<div class="error-box">The drivers could not be loaded: ${errorMessage(problem)}</div>`);
            }

        }

        /** Loaded anew, the form too, which a draw on its own would leave as typed. */
        async function reload(): Promise<void> {

            await load();

            if (!cancelled)
                content.querySelectorAll('form').forEach(form => form.reset());

        }


        // Limits typed and not yet saved are a draft like any other page's:
        // leaving asks first.
        const release = unsaved.heldBy(() => anyFormTypedSinceDrawn(content));

        void load();

        return () => { cancelled = true; release(); };

    }

};


/** Where an account stands, in the words of its badge. */
function wordFor(Driver: Driver): string {
    switch (Driver.state) {
        case 'pending':    return 'waits to be let in';
        case 'active':     return 'let in';
        case 'suspended':  return 'suspended';
    }
}

/** The colour of its badge. */
function badgeOf(Driver: Driver): string {
    switch (Driver.state) {
        case 'pending':    return 'warn';
        case 'active':     return 'ok';
        case 'suspended':  return 'error';
    }
}

/** A limit as a field shows it: empty where there is none. */
function valueOf(Value: number | undefined): string {
    return Value === undefined ? '' : String(Value);
}
