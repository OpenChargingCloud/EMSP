import type { TicketLimits } from './api/client';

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
