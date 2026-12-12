import { api, type OperatorRoot, type OperatorRoots, type Operators } from '../api/client';
import { auth } from '../auth';
import { must } from '@node/html';
import type { Page } from '@node/router';
import { mayButNot, reloadButton, shell } from '@node/shell';
import { errorMessage, field, formatTimestamp } from '@node/ui';
import { anyFormTypedSinceDrawn, unsaved } from '@node/unsaved';
import { html, nothing, render, type TemplateResult } from '@node/view';

/**
 * The roots of the charge point operators this EMSP knows: the certificates
 * their stations' keys are certified up to. This EMSP hands them out to the
 * apps of its accounts, which prove a station's challenge by them there and
 * then, offline too (whitepaper ChargingTickets, sections 10.2, 10.5 and 13).
 *
 * OCPI carries no roots yet, so whoever manages the roaming partners tells
 * them here, as they learn them where they learn of the CPO. A root is handed
 * out until its notAfter, and not after; it goes when its CPO is removed as a
 * roaming partner, or here.
 */
export const operatorRootsPage: Page = {

    title: 'CPO roots',

    render({ root }) {

        const content = shell(root, {
            active:    '/configuration/ocpi/roots',
            title:     'CPO roots',
            subtitle:  'The roots of the charge point operators, which the drivers\' apps prove a station by.',
            actions:   reloadButton(() => reload())
        });

        render(content, html`<div class="loading">Loading ...</div>`);

        const mayManage = auth.can('partners', 'edit');

        let cancelled = false;
        let store: Operators | null = null;

        /** What the last change said. */
        let news: string | null = null;


        /**
         * The whole page, whenever something on it changed: a draw changes
         * only what differs, so what is typed into the form stays.
         */
        function draw(): void {

            if (store === null)
                return;

            const operators = store;

            render(content, html`

                ${mayManage ? nothing : html`
                    <div class="notice">
                        ${mayButNot('look at the roots of the CPOs', 'tell or forget one')}
                    </div>
                `}

                <div id="root-news">${news === null ? nothing : html`<div class="notice ok">${news}</div>`}</div>

                <div class="cards">

                    <section class="card wide" id="root-list">

                        <h2><i class="fa-solid fa-certificate"></i> Handed out to the apps</h2>

                        <p class="hint">
                            The apps of this EMSP's accounts read these with their tickets, and again with every
                            status list. Where a station's challenge leads to none of them, an app starts all the
                            same and checks the challenge once it is online again.
                        </p>

                        ${table(operators.operators, 'No root of a CPO yet: the apps prove no station offline.', true)}

                    </section>

                    ${(operators.over ?? []).length === 0 ? nothing : html`
                        <section class="card wide" id="root-over">
                            <h2><i class="fa-solid fa-hourglass-end"></i> Over</h2>
                            <p class="hint">Past their notAfter: no longer handed out, and kept until they are forgotten.</p>
                            ${table(operators.over!, '', false)}
                        </section>
                    `}

                    ${mayManage ? addCard() : nothing}

                </div>
            `);

        }


        function table(operators: OperatorRoots[], none: string, good: boolean): TemplateResult {

            const rows = operators.flatMap(entry => entry.roots.map(one => ({ cpo: entry.cpo, root: one })));

            if (rows.length === 0)
                return html`<p class="muted">${none}</p>`;

            return html`
                <div class="table-scroll">
                    <table class="table">
                        <thead>
                            <tr>
                                <th>CPO</th>
                                <th>Root</th>
                                <th>kid</th>
                                <th>${good ? 'Until' : 'Was over'}</th>
                                <th></th>
                            </tr>
                        </thead>
                        <tbody>
                            ${rows.map(({ cpo, root }) => row(cpo, root))}
                        </tbody>
                    </table>
                </div>
            `;

        }


        function row(cpo: string, root: OperatorRoot): TemplateResult {

            return html`
                <tr>
                    <td><code>${cpo}</code></td>
                    <td class="small">${root.subject}</td>
                    <td class="small"><code title="${root.kid}">${root.kid.slice(0, 16)}…</code></td>
                    <td class="small muted">${formatTimestamp(root.notAfter)}</td>
                    <td class="right">
                        <button type="button" class="btn small danger root-remove" data-cpo="${cpo}" data-kid="${root.kid}"
                                ?disabled=${!mayManage} @click=${() => void remove(cpo, root)}>
                            Forget
                        </button>
                    </td>
                </tr>
            `;

        }


        function addCard(): TemplateResult {

            return html`
                <section class="card wide">

                    <h2><i class="fa-solid fa-plus"></i> Tell a root</h2>

                    <form id="root-form" class="form-stack" @submit=${add}>

                        <label>The CPO
                            <input type="text" name="cpo" placeholder="DE*GEF" maxlength="6" minlength="6" required
                                   pattern="[A-Za-z]{2}[*][A-Za-z0-9]{3}" class="capitals" />
                        </label>

                        <label>Its root
                            <textarea name="pem" rows="6" required placeholder="-----BEGIN CERTIFICATE-----&#10;..."></textarea>
                        </label>

                        <span class="hint">
                            One certificate of an authority, as the CPO hands it out with its peering, or as a roaming
                            network attests it: what its stations' keys are certified up to. It is handed out until its
                            notAfter.
                        </span>

                        <div class="form-actions">
                            <button type="submit" class="btn primary">Hand it out</button>
                            <span id="root-error" class="form-error" role="alert"></span>
                        </div>

                    </form>

                </section>
            `;

        }


        function add(event: SubmitEvent): void {

            event.preventDefault();

            void tell(event.currentTarget as HTMLFormElement);

        }


        async function tell(form: HTMLFormElement): Promise<void> {

            const error = must<HTMLElement>(content, '#root-error');
            error.textContent = '';

            try
            {

                const answer = await api.tickets.operators.add(field(form, 'cpo').toUpperCase(), field(form, 'pem'));

                if (cancelled)
                    return;

                store = answer;
                news  = answer.message ?? null;

                draw();

                // A draw leaves a form as it is typed into; this root was
                // told, so the form is emptied for the next.
                form.reset();

            }
            catch (problem)
            {
                if (!cancelled)
                    error.textContent = errorMessage(problem);
            }

        }


        async function remove(cpo: string, root: OperatorRoot): Promise<void> {

            if (!window.confirm(`Forget the root '${root.subject}' of ${cpo}?\n\nThe apps are no longer given it; those that hold it believe it until they read the roots again.`))
                return;

            try
            {

                const answer = await api.tickets.operators.remove(cpo, root.kid);

                if (cancelled)
                    return;

                store = answer;
                news  = answer.message ?? null;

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


        /**
         * The roots as the EMSP has them now, drawn over the page as it is -
         * what is typed into the form kept, as a draw keeps it.
         */
        async function load(): Promise<void> {

            try
            {
                const operators = await api.tickets.operators.get();

                if (cancelled)
                    return;

                store = operators;
                draw();
            }
            catch (problem)
            {
                if (!cancelled)
                    render(content, html`<div class="error-box">The roots of the CPOs could not be loaded: ${errorMessage(problem)}</div>`);
            }

        }

        /** Loaded anew - Reload - is what the EMSP has: the form emptied with it. */
        async function reload(): Promise<void> {

            news = null;

            await load();

            if (!cancelled)
                content.querySelectorAll('form').forEach(form => form.reset());

        }


        // A root typed and not yet told is a draft like any other page's:
        // leaving asks first.
        const release = unsaved.heldBy(() => anyFormTypedSinceDrawn(content));

        void load();

        return () => { cancelled = true; release(); };

    }

};
