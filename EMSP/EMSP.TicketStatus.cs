/*
 * Copyright (c) 2014-2027 GraphDefined GmbH <achim.friedland@graphdefined.com>
 * This file is part of EMSP <https://github.com/OpenChargingCloud/EMSP>
 *
 * Licensed under the Affero GPL license, Version 3.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.gnu.org/licenses/agpl.html
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

#region Usings

using Newtonsoft.Json.Linq;

using org.GraphDefined.Vanaheimr.Illias;

using cloud.charging.open.EMSP.Configuration;
using cloud.charging.open.EMSP.Drivers;

using cloud.charging.open.EMSP.Tickets;
using org.GraphDefined.Vanaheimr.COSE;
using org.GraphDefined.Vanaheimr.MetrologicalCBOR;

#endregion

namespace cloud.charging.open.EMSP
{

    /// <summary>
    /// What a station needs to decide on a charging ticket by itself, offline:
    /// the ticket issuers it believes the tickets by, and a status list of the
    /// tickets taken back, signed by the ticket issuer and believed for a
    /// while (contracts.ticketStatusHours). Both are public: the list is
    /// signed, and passed on unchanged by whoever carries it to a station -
    /// a charge point operator, its CSMS - so that none of them can take a
    /// ticket off it.
    /// </summary>
    public partial class EMSP
    {

        #region Data

        private readonly Lock         ticketStatusLock  = new();
        private Byte[]?               ticketStatus;
        private TicketStatusList?     ticketStatusList;
        private Boolean               ticketStatusStale = true;

        #endregion

        #region Properties

        /// <summary>
        /// How long a signed status list of the tickets is believed.
        /// </summary>
        public TimeSpan TicketStatusLifetime

            => TimeSpan.FromHours(contractSettings.TicketStatusHours ?? ContractsConfiguration.DefaultTicketStatusHours);

        #endregion


        #region SignedTicketStatus(out List)

        /// <summary>
        /// The status list of the tickets as a COSE_Sign, signed by the ticket
        /// issuer: signed anew once a ticket was taken back, and once half of
        /// its time is over - so that a station that gets it at any moment
        /// holds a list good for half the time at least. Every list is signed
        /// later than the one before, by a second at least, so that a station
        /// can tell which is the newer.
        /// </summary>
        /// <param name="List">What the list says.</param>
        public Byte[] SignedTicketStatus(out TicketStatusList List)
        {

            lock (ticketStatusLock)
            {

                var now = TimeProvider.GetUtcNow();

                if (ticketStatus     is not null &&
                    ticketStatusList is not null &&
                    !ticketStatusStale &&
                    now - ticketStatusList.IssuedAt < TicketStatusLifetime / 2)
                {
                    List = ticketStatusList;
                    return ticketStatus;
                }

                var issuedAt = DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds());

                if (ticketStatusList is not null && issuedAt <= ticketStatusList.IssuedAt)
                    issuedAt = ticketStatusList.IssuedAt.AddSeconds(1);

                var list     = new TicketStatusList(
                                   TicketParty,
                                   issuedAt,
                                   issuedAt + TicketStatusLifetime,
                                   TicketStatusList.Sorted(IssuedTickets.All.
                                                                         Where (ticket => ticket.IsRevoked && ticket.NotAfter > now).
                                                                         Select(ticket => Convert.FromHexString(ticket.Id)))
                               );

                var signed   = COSESign.Sign(
                                   list.Encode(),
                                   TicketIssuer.COSEKey,
                                   ChargingTicket.SignatureHeader(TicketIssuer.Algorithm, TicketIssuer.KeyId),
                                   BodyProtectedHeader: new COSEHeaders((COSEHeaderLabel.ContentType, CBORValue.FromText(TicketStatusList.ContentType)))
                               ).ToByteArray();

                ticketStatus       = signed;
                ticketStatusList   = list;
                ticketStatusStale  = false;

                List = list;
                return signed;

            }

        }

        #endregion

        #region (private) TicketStatusChanged()

        /// <summary>
        /// A ticket was taken back: the next status list is signed anew.
        /// </summary>
        private void TicketStatusChanged()
        {
            lock (ticketStatusLock)
            {
                ticketStatusStale = true;
            }
        }

        #endregion

        #region OfflineTicketsOf(Owner)

        /// <summary>
        /// The one kind of ticket an app of the given account asks for to
        /// charge at a station offline: the offline profile of this EMSP
        /// (contracts.offlineTickets, or its ticket limits), each limit no
        /// higher than the account's own - or null, where neither names a
        /// limit of energy or time, as a station offline starts on no ticket
        /// without one. Every app asks for exactly this, beginning at the
        /// start of the day in UTC, so that no ticket's limits or start single
        /// its holder out among the others.
        /// </summary>
        public TicketLimits? OfflineTicketsOf(String Owner)
        {

            var profile  = contractSettings.OfflineTickets ?? DefaultTicketLimits;
            var account  = TicketLimitsOf(Owner);

            var offline  = new TicketLimits(Lower(profile.MaxKW,           account.MaxKW),
                                            Lower(profile.MaxKWh,          account.MaxKWh),
                                            Lower(profile.MaxMinutes,      account.MaxMinutes),
                                            Lower(profile.MaxValidityDays, account.MaxValidityDays) ?? (UInt32) MaxTicketValidity.TotalDays,
                                            Lower(profile.MaxOpenTickets,  account.MaxOpenTickets));

            return offline.MaxKWh is null && offline.MaxMinutes is null
                       ? null
                       : offline;

        }

        private static T? Lower<T>(T? A, T? B) where T : struct, IComparable<T>

            => A is null ? B
             : B is null ? A
             : A.Value.CompareTo(B.Value) <= 0 ? A : B;

        #endregion

        #region OfflineTicketsJSON(Owner)

        /// <summary>
        /// The offline profile as an app reads it in GET /api/v1/tickets:
        /// the limits a ticket names, how many days it is good for from the
        /// start of the day (UTC) and how many an app holds - or null.
        /// </summary>
        public JObject? OfflineTicketsJSON(String Owner)
        {

            if (OfflineTicketsOf(Owner) is not TicketLimits offline)
                return null;

            var json = new JObject(
                           new JProperty("limits",        new TicketLimits(offline.MaxKW, offline.MaxKWh, offline.MaxMinutes).ToJSON()),
                           new JProperty("validityDays",  offline.MaxValidityDays),
                           new JProperty("notBefore",     "startOfDayUTC")
                       );

            if (offline.MaxOpenTickets is UInt32 count)
                json.Add("count", count);

            return json;

        }

        #endregion

        #region TicketIssuersJSON()

        /// <summary>
        /// The ticket issuers a station believes this EMSP's tickets and its
        /// status lists by: one of each algorithm this EMSP lists, the first
        /// the one that signs now - each with the key id its signatures name.
        /// </summary>
        public JObject TicketIssuersJSON()

            => new (
                   new JProperty("emsp",           TicketParty),
                   new JProperty("statusLifetime", (Int32) TicketStatusLifetime.TotalSeconds),
                   new JProperty("issuers",        new JArray(TicketIssuers.Select(issuer => new JObject(
                                                       new JProperty("algorithm",    issuer.Algorithm.Name),
                                                       new JProperty("kid",          Convert.ToHexString(issuer.KeyId)),
                                                       new JProperty("signs",        ReferenceEquals(issuer, TicketIssuer)),
                                                       new JProperty("subject",      issuer.Subject),
                                                       new JProperty("notAfter",     issuer.NotAfter.ToString("o")),
                                                       new JProperty("pem",          issuer.CertificatePEM)
                                                   ))))
               );

        #endregion

    }

}
