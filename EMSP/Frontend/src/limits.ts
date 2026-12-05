import type { TicketConditions, TicketLimits } from './api/client';

/**
 * What a charging ticket may promise at the most, in a few words - "20 kWh,
 * 1 open ticket", or "no limits": as the drivers' page shows an account's, and
 * as a driver's own page says what their tickets are held to.
 */
export function limitsText(Limits: TicketLimits): string {

    const words = [] as string[];

    if (Limits.maxKW           !== undefined) words.push(`${Limits.maxKW} kW`);
    if (Limits.maxKWh          !== undefined) words.push(`${Limits.maxKWh} kWh`);
    if (Limits.maxMinutes      !== undefined) words.push(`${Limits.maxMinutes} minutes`);
    if (Limits.maxValidityDays !== undefined) words.push(`${Limits.maxValidityDays} ${Limits.maxValidityDays === 1 ? 'day' : 'days'} of validity`);
    if (Limits.maxOpenTickets  !== undefined) words.push(`${Limits.maxOpenTickets} open ${Limits.maxOpenTickets === 1 ? 'ticket' : 'tickets'}`);

    return words.length === 0 ? 'no limits' : words.join(', ');

}

/**
 * Where a charging ticket may be used, in a few words - "AC, in DE, AT, with
 * DE*GEF", or "anywhere": as the drivers' page shows what an account's
 * tickets have to say, and the tickets' list what one says.
 */
export function conditionsText(Conditions: TicketConditions | null | undefined): string {

    const words = [] as string[];

    if (Conditions?.current   !== undefined) words.push(Conditions.current);
    if (Conditions?.countries !== undefined) words.push(`in ${Conditions.countries.join(', ')}`);
    if (Conditions?.cpos      !== undefined) words.push(`with ${Conditions.cpos.join(', ')}`);
    if (Conditions?.evses     !== undefined) words.push(`at ${Conditions.evses.join(', ')}`);

    return words.length === 0 ? 'anywhere' : words.join(', ');

}

/**
 * The entries of a list typed into a field - "de, at" or "DE AT" -, upper
 * case, as a ticket names them; none, where nothing was typed.
 */
export function listOf(Typed: string): string[] | undefined {

    const entries = Typed.split(/[\s,;]+/).map(entry => entry.trim().toUpperCase()).filter(entry => entry.length > 0);

    return entries.length === 0 ? undefined : [ ...new Set(entries) ];

}

/**
 * Why a ticket with the given conditions is not within what its account's
 * tickets have to say - a condition asked for not named, or more than it
 * allows - or null: said before anything is made, as the EMSP would refuse
 * it.
 */
export function whyNotWithin(Required: TicketConditions | undefined, Given: TicketConditions): string | null {

    if (Required === undefined)
        return null;

    if (Required.current !== undefined && Given.current !== Required.current)
        return `Your tickets charge with ${Required.current} alone: choose ${Required.current}.`;

    const lists = [
        [ 'countries', 'in',   Required.countries, Given.countries ],
        [ 'CPOs',      'with', Required.cpos,      Given.cpos      ],
        [ 'EVSEs',     'at',   Required.evses,     Given.evses     ]
    ] as const;

    for (const [ what, preposition, allowed, named ] of lists) {

        if (allowed === undefined)
            continue;

        if (named === undefined)
            return `Your tickets charge ${preposition} ${allowed.join(', ')} alone: name the ${what}.`;

        const even   = (Text: string) => Text.replace(/[*\- ]/g, '').toUpperCase();
        const beyond = named.filter(entry => !allowed.some(one => even(one) === even(entry)));

        if (beyond.length > 0)
            return `Your tickets charge ${preposition} ${allowed.join(', ')} alone, and not ${preposition} ${beyond.join(', ')}.`;

    }

    return null;

}
