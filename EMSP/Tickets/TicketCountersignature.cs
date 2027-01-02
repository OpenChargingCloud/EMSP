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

using org.GraphDefined.Vanaheimr.Illias;
using org.GraphDefined.Vanaheimr.MetrologicalCBOR;

#endregion

namespace cloud.charging.open.EMSP.Tickets
{

    /// <summary>
    /// What this EMSP adds to a start or a stop request the holder of a
    /// ticket made: its own signature, by the ticket issuer. The request
    /// itself - how it is read and whether the ticket's key signed it - is
    /// the station's as much as this EMSP's, and lies in WWCP_CoreData.
    /// </summary>
    public static class TicketCountersignature
    {

        #region Countersign(this Request, Issuer, Token, AuthRef, SignedAt)

        /// <summary>
        /// The request with this EMSP's signature added: of the ticket
        /// issuer's algorithm, kid the
        /// SHA-256 of the ticket issuer's certificate, the token, the
        /// authorization reference and when it signed in its protected header.
        /// </summary>
        public static Byte[] Countersign(this TicketRequest  Request,
                                         SigningKey          Issuer,
                                         String              Token,
                                         String              AuthRef,
                                         DateTimeOffset      SignedAt)

            => Request.Message.AddSignature(
                   Issuer.COSEKey,
                   ChargingTicket.SignatureHeader(Issuer.Algorithm, Issuer.KeyId).
                       Set(CBORValue.FromText(TicketRequest.TokenLabel),     CBORValue.FromText(Token)).
                       Set(CBORValue.FromText(TicketRequest.AuthRefLabel),   CBORValue.FromText(AuthRef)).
                       Set(CBORValue.FromText(TicketRequest.SignedAtLabel),  CBORValue.FromInt64(SignedAt.ToUnixTimeSeconds()))
               ).ToByteArray();

        #endregion

    }

}
