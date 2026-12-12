/*
 * Copyright (c) 2014-2026 GraphDefined GmbH <achim.friedland@graphdefined.com>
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

using System.Diagnostics.CodeAnalysis;
using System.Text;

using Newtonsoft.Json.Linq;

using org.GraphDefined.Vanaheimr.Hermod.HTTP;

using cloud.charging.open.protocols.WWCP.Node.Web;

#endregion

namespace cloud.charging.open.EMSP
{

    /// <summary>
    /// The part of the JSON API that is a driver's long-term keys and the
    /// charging tickets signed with them.
    /// </summary>
    /// <remarks>
    /// Running is for one's own keys and tickets, editing for everybody's -
    /// as the contracts have it. A ticket request is a COSE_Sign: sent as
    /// CBOR, or in JSON as {"request": "&lt;base64&gt;"}; the ticket comes
    /// back the same way it was asked for.
    /// </remarks>
    public partial class EMSPHTTPAPI
    {

        #region (private) RegisterTicketRoutes()

        /// <summary>
        /// Everything under /v1/account-keys and /v1/tickets.
        /// </summary>
        private void RegisterTicketRoutes()
        {

            AddHandler(HTTPPath.Root + "v1/account-keys",               GetAccountKeys,     HTTPMethod.GET);
            AddHandler(HTTPPath.Root + "v1/account-keys",               PostAccountKey,     HTTPMethod.POST);
            AddHandler(HTTPPath.Root + "v1/account-keys/{id}/revoke",   PostRevokeKey,      HTTPMethod.POST);
            AddHandler(HTTPPath.Root + "v1/account-keys/ca.pem",        GetAccountCA,       HTTPMethod.GET);

            AddHandler(HTTPPath.Root + "v1/tickets",                    GetTickets,         HTTPMethod.GET);
            AddHandler(HTTPPath.Root + "v1/tickets",                    PostTicket,         HTTPMethod.POST);
            AddHandler(HTTPPath.Root + "v1/tickets/issuer.pem",         GetTicketIssuer,    HTTPMethod.GET);
            AddHandler(HTTPPath.Root + "v1/tickets/revoked",            GetRevokedTickets,  HTTPMethod.GET);
            AddHandler(HTTPPath.Root + "v1/tickets/status",             GetTicketStatus,    HTTPMethod.GET);
            AddHandler(HTTPPath.Root + "v1/tickets/issuers",            GetTicketIssuers,   HTTPMethod.GET);
            AddHandler(HTTPPath.Root + "v1/tickets/operators",          GetOperatorRoots,   HTTPMethod.GET);
            AddHandler(HTTPPath.Root + "v1/tickets/operators",          PostOperatorRoot,   HTTPMethod.POST);
            AddHandler(HTTPPath.Root + "v1/tickets/operators/{cpo}/roots/{kid}",
                                                                        DeleteOperatorRoot, HTTPMethod.DELETE);
            AddHandler(HTTPPath.Root + "v1/tickets/doubleUses",         GetDoubleUses,      HTTPMethod.GET);
            AddHandler(HTTPPath.Root + "v1/tickets/doubleUses",         PostDoubleUse,      HTTPMethod.POST);
            AddHandler(HTTPPath.Root + "v1/tickets/{id}",               GetTicket,          HTTPMethod.GET);
            AddHandler(HTTPPath.Root + "v1/tickets/{id}/start",         PostTicketStart,    HTTPMethod.POST);
            AddHandler(HTTPPath.Root + "v1/tickets/{id}/stop",          PostTicketStop,     HTTPMethod.POST);
            AddHandler(HTTPPath.Root + "v1/tickets/{id}/revoke",        PostRevokeTicket,   HTTPMethod.POST);

        }

        #endregion


        #region (private) GetAccountKeys(Request)

        /// <summary>
        /// GET /api/v1/account-keys: the account certificates of whoever asks,
        /// or everybody's for whoever may manage them - with the account CA.
        /// </summary>
        private Task<HTTPResponse> GetAccountKeys(HTTPRequest Request)
        {

            if (!TryGetUser(Request, out var user, out var unauthorized))
                return Task.FromResult(unauthorized);

            var own         = EMSP.IsAllowed(user, [ Permission.Run (EMSPAccess.Tickets) ]);
            var everybodys  = EMSP.IsAllowed(user, [ Permission.Edit(EMSPAccess.Tickets) ]);

            if (!own && !everybodys)
                return Task.FromResult(RefusePermission(Request, user, [ Permission.Run(EMSPAccess.Tickets) ], null));

            return Task.FromResult(JSONResponse(Request, HTTPStatusCode.OK, EMSP.AccountCertificatesJSON(user.Id.ToString(), everybodys)));

        }

        #endregion

        #region (private) PostAccountKey(Request)

        /// <summary>
        /// POST /api/v1/account-keys with {"csr", "label"}: an account
        /// certificate for the key in the request.
        /// </summary>
        private async Task<HTTPResponse> PostAccountKey(HTTPRequest Request)
        {

            if (!TryAuthorize(Request, Permission.Run(EMSPAccess.Tickets), true, out var user, out var refused))
                return refused;

            if (!TryParseJSONObject(Request, out var json, out var errorResponse))
                return errorResponse;

            var result = await EMSP.IssueAccountCertificateAsync(user, json.Value<String>("csr"), json.Value<String>("label"));

            if (!result.Success)
                return NotChanged(Request, HTTPStatusCode.BadRequest, result.Message, result.NotSaved);

            var response = new JObject(new JProperty("message", result.Message));

            foreach (var property in result.Data!.Properties())
                response[property.Name] = property.Value;

            response["accountKeys"] = EMSP.AccountCertificatesJSON(user.Id.ToString(), EMSP.IsAllowed(user, [ Permission.Edit(EMSPAccess.Tickets) ]));

            return JSONResponse(Request, HTTPStatusCode.Created, response);

        }

        #endregion

        #region (private) PostRevokeKey(Request)

        /// <summary>
        /// POST /api/v1/account-keys/{id}/revoke: an account certificate taken
        /// back - one's own, or anybody's for whoever may manage them.
        /// </summary>
        private async Task<HTTPResponse> PostRevokeKey(HTTPRequest Request)
        {

            if (RefuseCrossSite(Request) is HTTPResponse crossSite)
                return crossSite;

            if (!TryGetUser(Request, out var user, out var unauthorized))
                return unauthorized;

            var own         = EMSP.IsAllowed(user, [ Permission.Run (EMSPAccess.Tickets) ]);
            var everybodys  = EMSP.IsAllowed(user, [ Permission.Edit(EMSPAccess.Tickets) ]);

            if (!own && !everybodys)
                return RefusePermission(Request, user, [ Permission.Run(EMSPAccess.Tickets) ], null);

            var id = Request.ParsedURLParameters.Length > 0 ? Request.ParsedURLParameters[0] : "";

            // Somebody else's is none of theirs: the same 404 as one that does
            // not exist.
            if (!EMSP.AccountCertificates.TryGet(id, out var certificate) ||
                (!everybodys && !String.Equals(certificate.Owner, user.Id.ToString(), StringComparison.OrdinalIgnoreCase)))
                return ErrorJSON(Request, HTTPStatusCode.NotFound, $"You have no account certificate {id}.");

            var result = await EMSP.RevokeAccountCertificateAsync(certificate.Id, user);

            if (!result.Success)
                return NotChanged(Request, HTTPStatusCode.Conflict, result.Message, result.NotSaved);

            return JSONResponse(Request, HTTPStatusCode.OK, new JObject(
                       new JProperty("message",      result.Message),
                       new JProperty("accountKeys",  EMSP.AccountCertificatesJSON(user.Id.ToString(), everybodys))
                   ));

        }

        #endregion


        #region (private) GetTickets(Request)

        /// <summary>
        /// GET /api/v1/tickets: the charging tickets of whoever asks, or
        /// everybody's for whoever may manage them - with the ticket issuer.
        /// </summary>
        private Task<HTTPResponse> GetTickets(HTTPRequest Request)
        {

            if (!TryGetUser(Request, out var user, out var unauthorized))
                return Task.FromResult(unauthorized);

            var own         = EMSP.IsAllowed(user, [ Permission.Run (EMSPAccess.Tickets) ]);
            var everybodys  = EMSP.IsAllowed(user, [ Permission.Edit(EMSPAccess.Tickets) ]);

            if (!own && !everybodys)
                return Task.FromResult(RefusePermission(Request, user, [ Permission.Run(EMSPAccess.Tickets) ], null));

            return Task.FromResult(JSONResponse(Request, HTTPStatusCode.OK, EMSP.TicketsJSON(user.Id.ToString(), everybodys)));

        }

        #endregion

        #region (private) PostTicket(Request)

        /// <summary>
        /// POST /api/v1/tickets: a ticket request, a COSE_Sign - as CBOR
        /// (application/cose or application/cbor), or in JSON as
        /// {"request": "&lt;base64&gt;"} - answered with the ticket signed by
        /// this EMSP, the same way.
        /// </summary>
        private async Task<HTTPResponse> PostTicket(HTTPRequest Request)
        {

            if (!TryAuthorize(Request, Permission.Run(EMSPAccess.Tickets), true, out var user, out var refused))
                return refused;

            var asCBOR   = Request.ContentType?.MediaType is "application/cose" or "application/cbor";
            Byte[] bytes;

            if (asCBOR)
                bytes = Request.HTTPBody?.ToArray() ?? [];

            else
            {

                if (!TryParseJSONObject(Request, out var json, out var errorResponse))
                    return errorResponse;

                try
                {
                    bytes = Convert.FromBase64String(json.Value<String>("request") ?? "");
                }
                catch (FormatException)
                {
                    return ErrorJSON(Request, HTTPStatusCode.BadRequest, "A 'request' is required: the COSE_Sign of the ticket, in Base64.");
                }

            }

            if (bytes.Length == 0)
                return ErrorJSON(Request, HTTPStatusCode.BadRequest, "A ticket request is required: the COSE_Sign of the ticket.");

            if (bytes.Length > MaxTicketMessageSize)
                return ErrorJSON(Request, HTTPStatusCode.BadRequest, $"A ticket request is a few thousand bytes, and this is more than {MaxTicketMessageSize}.");

            var result = await EMSP.IssueTicketAsync(user, bytes);

            if (!result.Success)
                return NotChanged(Request, HTTPStatusCode.BadRequest, result.Message, result.NotSaved);

            if (asCBOR)
                return new HTTPResponse.Builder(Request) {
                           HTTPStatusCode  = HTTPStatusCode.Created,
                           ContentType     = HTTPContentType.TryParse("application/cose", out var cose) ? cose : HTTPContentType.Application.OCTETSTREAM,
                           Content         = Convert.FromBase64String(result.Data!.Value<String>("ticket")!),
                           CacheControl    = "no-store"
                       }.WithCommonSecurityHeaders().AsImmutable;

            var response = new JObject(new JProperty("message", result.Message));

            foreach (var property in result.Data!.Properties())
                response[property.Name] = property.Value;

            return JSONResponse(Request, HTTPStatusCode.Created, response);

        }

        #endregion


        #region (private) GetTicket(Request)

        /// <summary>
        /// GET /api/v1/tickets/{id}: one of one's own tickets, and what became
        /// of the starts made with it - for the account it was issued to alone;
        /// anybody else's, like one never issued, is 404.
        /// </summary>
        private async Task<HTTPResponse> GetTicket(HTTPRequest Request)
        {

            if (!TryGetUser(Request, out var user, out var unauthorized))
                return unauthorized;

            if (!EMSP.IsAllowed(user, [ Permission.Run(EMSPAccess.Tickets) ]))
                return RefusePermission(Request, user, [ Permission.Run(EMSPAccess.Tickets) ], null);

            var id = TicketIdOf(Request);

            return await EMSP.TicketJSONAsync(user, id) is JObject ticket
                       ? JSONResponse(Request, HTTPStatusCode.OK, ticket)
                       : ErrorJSON(Request, HTTPStatusCode.NotFound, $"This EMSP issued you no ticket '{id}'.");

        }

        #endregion

        #region (private) PostTicketStart(Request) / PostTicketStop(Request)

        /// <summary>
        /// POST /api/v1/tickets/{id}/start with {"ticket", "request"}, both in
        /// Base64: a start request of the holder of the ticket, countersigned
        /// and sent to the charge point operator - answered with
        /// {"request", "token", "authRef"} where the CPO accepted it.
        /// </summary>
        private async Task<HTTPResponse> PostTicketStart(HTTPRequest Request)
        {

            if (!TryAuthorize(Request, Permission.Run(EMSPAccess.Tickets), true, out var user, out var refused))
                return refused;

            if (!TryReadTicketBody(Request, [ "ticket", "request" ], out var parts, out var errorResponse))
                return errorResponse;

            return TicketCommandAnswer(
                       Request,
                       await EMSP.StartWithTicketAsync(user, TicketIdOf(Request), parts[0], parts[1])
                   );

        }

        /// <summary>
        /// POST /api/v1/tickets/{id}/stop with {"ticket", "start", "request"},
        /// all in Base64: a stop request of the holder of the ticket, of a
        /// start this EMSP countersigned - answered with {"request"} where the
        /// CPO accepted it.
        /// </summary>
        private async Task<HTTPResponse> PostTicketStop(HTTPRequest Request)
        {

            if (!TryAuthorize(Request, Permission.Run(EMSPAccess.Tickets), true, out var user, out var refused))
                return refused;

            if (!TryReadTicketBody(Request, [ "ticket", "start", "request" ], out var parts, out var errorResponse))
                return errorResponse;

            return TicketCommandAnswer(
                       Request,
                       await EMSP.StopWithTicketAsync(user, TicketIdOf(Request), parts[0], parts[1], parts[2])
                   );

        }

        private static String TicketIdOf(HTTPRequest Request)
            => Request.ParsedURLParameters.Length > 0 ? Request.ParsedURLParameters[0] : "";

        /// <summary>
        /// The most bytes a ticket, a ticket request, a start or a stop
        /// request may have: 16 KiB. Of keys on P-256 they are a few hundred
        /// bytes; of the composite of ML-DSA-44 and Ed25519 a ticket is some
        /// 6.5 KB - its key 1344 bytes, each of its two signatures 2484.
        /// </summary>
        public const Int32 MaxTicketMessageSize = 16_384;

        /// <summary>
        /// The parts of a start or a stop body, each in Base64 and a few
        /// thousand bytes at the most - a ticket, a start, a request.
        /// </summary>
        private Boolean TryReadTicketBody(HTTPRequest                               Request,
                                          String[]                                  Names,
                                          out Byte[][]                              Parts,
                                          [NotNullWhen(false)] out HTTPResponse?    ErrorResponse)
        {

            Parts = new Byte[Names.Length][];

            if (!TryParseJSONObject(Request, out var json, out ErrorResponse))
                return false;

            for (var i = 0; i < Names.Length; i++)
            {

                try
                {
                    Parts[i] = Convert.FromBase64String(json.Value<String>(Names[i]) ?? "");
                }
                catch (FormatException)
                {
                    Parts[i] = [];
                }

                if (Parts[i].Length == 0 || Parts[i].Length > MaxTicketMessageSize)
                {
                    ErrorResponse = ErrorJSON(Request, HTTPStatusCode.BadRequest, $"A '{Names[i]}' is required: its COSE_Sign in Base64, of {MaxTicketMessageSize} bytes at the most - in {{{String.Join(", ", Names.Select(name => $"\"{name}\""))}}}.");
                    return false;
                }

            }

            ErrorResponse = null;
            return true;

        }

        /// <summary>
        /// The answer to a start or a stop: 200 with what the CPO accepted, or
        /// what was wrong - 400 with the request, 409 with what this EMSP
        /// knows, 502 where the CPO did not accept it, 500 where this EMSP
        /// could not write it down.
        /// </summary>
        private static HTTPResponse TicketCommandAnswer(HTTPRequest          Request,
                                                        TicketCommandResult  Result)
        {

            if (!Result.Success)
                return ErrorJSON(
                           Request,
                           Result.Refusal switch {
                               TicketRefusal.Conflict  => HTTPStatusCode.Conflict,
                               TicketRefusal.Partner   => HTTPStatusCode.BadGateway,
                               TicketRefusal.NotSaved  => HTTPStatusCode.InternalServerError,
                               _                       => HTTPStatusCode.BadRequest
                           },
                           Result.Message
                       );

            var response = new JObject(new JProperty("message", Result.Message));

            foreach (var property in Result.Data!.Properties())
                response[property.Name] = property.Value;

            return JSONResponse(Request, HTTPStatusCode.OK, response);

        }

        #endregion


        #region (private) PostRevokeTicket(Request) / GetRevokedTickets(Request)

        /// <summary>
        /// POST /api/v1/tickets/{id}/revoke: a charging ticket taken back - one's
        /// own, or anybody's for whoever may manage them.
        /// </summary>
        private async Task<HTTPResponse> PostRevokeTicket(HTTPRequest Request)
        {

            if (RefuseCrossSite(Request) is HTTPResponse crossSite)
                return crossSite;

            if (!TryGetUser(Request, out var user, out var unauthorized))
                return unauthorized;

            var own         = EMSP.IsAllowed(user, [ Permission.Run (EMSPAccess.Tickets) ]);
            var everybodys  = EMSP.IsAllowed(user, [ Permission.Edit(EMSPAccess.Tickets) ]);

            if (!own && !everybodys)
                return RefusePermission(Request, user, [ Permission.Run(EMSPAccess.Tickets) ], null);

            var id = TicketIdOf(Request);

            // Somebody else's is none of theirs: the same 404 as one never issued.
            if (!EMSP.IssuedTickets.TryGet(id, out var ticket) ||
                (!everybodys && !String.Equals(ticket.Owner, user.Id.ToString(), StringComparison.OrdinalIgnoreCase)))
                return ErrorJSON(Request, HTTPStatusCode.NotFound, $"This EMSP issued you no ticket '{id}'.");

            var result = await EMSP.RevokeTicketAsync(ticket.Id, user);

            if (!result.Success)
                return NotChanged(Request, HTTPStatusCode.Conflict, result.Message, result.NotSaved);

            return JSONResponse(Request, HTTPStatusCode.OK, new JObject(
                       new JProperty("message",  result.Message),
                       new JProperty("tickets",  EMSP.TicketsJSON(user.Id.ToString(), everybodys))
                   ));

        }

        /// <summary>
        /// GET /api/v1/tickets/revoked: the tickets taken back that are not over
        /// yet - what a charge point operator refuses them by - behind the
        /// sign-in, as the ticket issuer is.
        /// </summary>
        private Task<HTTPResponse> GetRevokedTickets(HTTPRequest Request)
        {

            if (!TryGetUser(Request, out _, out var unauthorized))
                return Task.FromResult(unauthorized);

            return Task.FromResult(JSONResponse(Request, HTTPStatusCode.OK, EMSP.RevokedTicketsJSON()));

        }

        #endregion

        #region (private) GetTicketStatus(Request) / GetTicketIssuers(Request)

        /// <summary>
        /// GET /api/v1/tickets/status: the status list of the tickets, signed
        /// by the ticket issuer - a COSE_Sign of
        /// "application/ticket-status+cbor", as application/cose - asked for
        /// by anybody: it is signed, and whoever passes it on to a station
        /// passes it on unchanged. It may be kept until it says it is over.
        /// </summary>
        private Task<HTTPResponse> GetTicketStatus(HTTPRequest Request)
        {

            var signed = EMSP.SignedTicketStatus(out _);

            return Task.FromResult(
                       new HTTPResponse.Builder(Request) {
                           HTTPStatusCode  = HTTPStatusCode.OK,
                           ContentType     = HTTPContentType.TryParse("application/cose", out var cose) ? cose : HTTPContentType.Application.OCTETSTREAM,
                           Content         = signed,
                           CacheControl    = "no-cache"
                       }.WithCommonSecurityHeaders().AsImmutable
                   );

        }

        /// <summary>
        /// GET /api/v1/tickets/issuers: the ticket issuers a station believes
        /// this EMSP's tickets and status lists by, with their certificates -
        /// asked for by anybody: they are public keys. Whether they are this
        /// EMSP's, a charge point operator learns where it learns of this
        /// EMSP, not from here alone.
        /// </summary>
        private Task<HTTPResponse> GetTicketIssuers(HTTPRequest Request)

            => Task.FromResult(JSONResponse(Request, HTTPStatusCode.OK, EMSP.TicketIssuersJSON()));

        #endregion

        #region (private) GetOperatorRoots(Request) / PostOperatorRoot(Request) / DeleteOperatorRoot(Request)

        /// <summary>
        /// GET /api/v1/tickets/operators: the roots of the charge point
        /// operators this EMSP knows, by which an app proves a station's
        /// challenge offline - {"operators": [{"cpo", "roots": [{"kid",
        /// "subject", "notAfter", "pem"}]}]}, the roots still believed. Asked
        /// for by the apps of this EMSP's accounts alone: the roots are public
        /// keys, but the list tells with whom this EMSP peers - and to whoever
        /// may look at the roaming partners, for the page of the roots.
        /// Whoever manages them gets those that are over as well, as "over".
        /// </summary>
        private Task<HTTPResponse> GetOperatorRoots(HTTPRequest Request)
        {

            if (!TryGetUser(Request, out var user, out var unauthorized))
                return Task.FromResult(unauthorized);

            var mayManage = EMSP.IsAllowed(user, [ Permission.Edit(EMSPAccess.Partners) ]);

            if (!mayManage &&
                !EMSP.IsAllowed(user, [ Permission.Read(EMSPAccess.Partners) ]) &&
                !EMSP.IsAllowed(user, [ Permission.Run (EMSPAccess.Tickets) ]) &&
                !EMSP.IsAllowed(user, [ Permission.Edit(EMSPAccess.Tickets) ]))
                return Task.FromResult(RefusePermission(Request, user, [ Permission.Run(EMSPAccess.Tickets) ], null));

            return Task.FromResult(JSONResponse(Request, HTTPStatusCode.OK, EMSP.OperatorRootsJSON(IncludeOver: mayManage)));

        }

        /// <summary>
        /// POST /api/v1/tickets/operators with {"cpo", "pem"}: a root of a
        /// charge point operator, one certificate of an authority in PEM -
        /// told by whoever manages the roaming partners, as OCPI carries no
        /// roots yet. 201 where it is new, 200 where the CPO held it already.
        /// </summary>
        private async Task<HTTPResponse> PostOperatorRoot(HTTPRequest Request)
        {

            if (!TryAuthorize(Request, Permission.Edit(EMSPAccess.Partners), true, out var user, out var refused))
                return refused;

            if (!TryParseJSONObject(Request, out var json, out var errorResponse))
                return errorResponse;

            var before  = EMSP.OperatorRoots.All.Count;
            var result  = await EMSP.AddOperatorRootAsync(user, json.Value<String>("cpo"), json.Value<String>("pem"));

            if (!result.Success)
                return NotChanged(Request, result.NotSaved ? HTTPStatusCode.InternalServerError : HTTPStatusCode.BadRequest, result.Message, result.NotSaved);

            return JSONResponse(Request,
                                EMSP.OperatorRoots.All.Count > before ? HTTPStatusCode.Created : HTTPStatusCode.OK,
                                WithMessage(result));

        }

        /// <summary>
        /// DELETE /api/v1/tickets/operators/{cpo}/roots/{kid}: a root of a
        /// charge point operator forgotten - 404 where it holds none of that
        /// kid.
        /// </summary>
        private async Task<HTTPResponse> DeleteOperatorRoot(HTTPRequest Request)
        {

            if (!TryAuthorize(Request, Permission.Edit(EMSPAccess.Partners), true, out var user, out var refused))
                return refused;

            var cpo     = Request.ParsedURLParameters.Length > 0 ? Uri.UnescapeDataString(Request.ParsedURLParameters[0]) : "";
            var kid     = Request.ParsedURLParameters.Length > 1 ? Request.ParsedURLParameters[1] : "";

            var result  = await EMSP.RemoveOperatorRootAsync(user, cpo, kid);

            if (!result.Success)
                return NotChanged(Request, result.NotSaved ? HTTPStatusCode.InternalServerError : HTTPStatusCode.NotFound, result.Message, result.NotSaved);

            return JSONResponse(Request, HTTPStatusCode.OK, WithMessage(result));

        }

        /// <summary>The data of a result, with its message first.</summary>
        private static JObject WithMessage(OCPI.OCPIOperationResult Result)
        {

            var response = new JObject(new JProperty("message", Result.Message));

            foreach (var property in Result.Data?.Properties() ?? [])
                response[property.Name] = property.Value;

            return response;

        }

        #endregion

        #region (private) GetDoubleUses(Request) / PostDoubleUse(Request)

        /// <summary>
        /// GET /api/v1/tickets/doubleUses: the tickets started on twice that
        /// this EMSP learned of, and what it took back for them - for whoever
        /// may manage everybody's tickets.
        /// </summary>
        private Task<HTTPResponse> GetDoubleUses(HTTPRequest Request)
        {

            if (!TryAuthorize(Request, Permission.Edit(EMSPAccess.Tickets), false, out _, out var refused))
                return Task.FromResult(refused);

            return Task.FromResult(JSONResponse(Request, HTTPStatusCode.OK, EMSP.TicketDoubleUsesJSON()));

        }

        /// <summary>
        /// POST /api/v1/tickets/doubleUses: a charge point operator - its CSMS -
        /// reporting a ticket it saw in the transactions of two of its
        /// stations, with the OCPI token this EMSP gave it, as it is or in
        /// Base64: {"ticketId", "emsp", "uses": [ ... ]}. Every open ticket of
        /// the account is taken back; a report of the same ticket again, as
        /// a third use comes in, takes back what was issued since.
        /// </summary>
        private async Task<HTTPResponse> PostDoubleUse(HTTPRequest Request)
        {

            if (EMSP.PartnerOfOCPIToken(Request.Authorization) is not OCPI.RemotePartySummary partner)
                return ErrorJSON(Request, HTTPStatusCode.Unauthorized, "A double use is reported by a charge point operator, with the OCPI token this EMSP gave it.");

            if (!TryParseJSONObject(Request, out var json, out var errorResponse))
                return errorResponse;

            var (status, answer) = await EMSP.ReportTicketDoubleUseAsync(json, partner.Id.ToString());

            return status == HTTPStatusCode.OK
                       ? JSONResponse(Request, status, answer)
                       : ErrorJSON   (Request, status, answer.Value<String>("description") ?? "");

        }

        #endregion

        #region (private) GetAccountCA(Request) / GetTicketIssuer(Request)

        /// <summary>
        /// GET /api/v1/account-keys/ca.pem: what the account certificates are
        /// signed by.
        /// </summary>
        private Task<HTTPResponse> GetAccountCA(HTTPRequest Request)
            => PEMFile(Request, EMSP.AccountCA.CertificatePEM);

        /// <summary>
        /// GET /api/v1/tickets/issuer.pem: what a charge point operator
        /// believes this EMSP's charging tickets by.
        /// </summary>
        private Task<HTTPResponse> GetTicketIssuer(HTTPRequest Request)
            => PEMFile(Request, EMSP.TicketIssuer.CertificatePEM);

        /// <summary>
        /// A certificate as a file, behind the sign-in like everything below
        /// /api - as the MO root is.
        /// </summary>
        private Task<HTTPResponse> PEMFile(HTTPRequest Request, String PEM)
        {

            if (!TryGetUser(Request, out _, out var unauthorized))
                return Task.FromResult(unauthorized);

            return Task.FromResult(
                       new HTTPResponse.Builder(Request) {
                           HTTPStatusCode  = HTTPStatusCode.OK,
                           ContentType     = HTTPContentType.Text.PLAIN,
                           Content         = Encoding.UTF8.GetBytes(PEM),
                           CacheControl    = "no-store"
                       }.WithCommonSecurityHeaders().AsImmutable
                   );

        }

        #endregion

    }

}
