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

using Newtonsoft.Json.Linq;

using org.GraphDefined.Vanaheimr.Hermod.HTTP;

using cloud.charging.open.EMSP.OCPI;

using cloud.charging.open.protocols.WWCP.Node.Web;

#endregion

namespace cloud.charging.open.EMSP
{

    /// <summary>
    /// The part of the JSON API that is about OCPI: who this EMSP is and where
    /// it is, the roaming partners, the tokens of its customers, and what the
    /// partners pushed.
    /// </summary>
    /// <remarks>
    /// Three groups of routes and three resources. Reading is reading, and
    /// includes what the partners sent - a session is a record about a
    /// customer, but so is the log. Issuing tokens is the operator's daily
    /// work. Adding a partner hands a foreign system the right to push into
    /// this EMSP, and is the highest of the three. See
    /// <see cref="EMSPAccess"/>.
    ///
    /// A partner's tokens travel to the browser only for whoever may manage
    /// partners: the token this EMSP handed out is what the operator has to
    /// give the partner, so it has to be shown to them - and to nobody else,
    /// because it opens this EMSP.
    /// </remarks>
    public partial class EMSPHTTPAPI
    {

        #region (private) RegisterOCPIRoutes()

        /// <summary>
        /// Everything under /v1/configuration/ocpi and /v1/ocpi.
        /// </summary>
        private void RegisterOCPIRoutes()
        {

            AddHandler(HTTPPath.Root + "v1/configuration/ocpi",                    GetOCPIConfiguration,  HTTPMethod.GET);

            AddHandler(HTTPPath.Root + "v1/ocpi/partners",                         GetPartners,           HTTPMethod.GET);
            AddHandler(HTTPPath.Root + "v1/ocpi/partners",                         PostPartner,           HTTPMethod.POST);
            AddHandler(HTTPPath.Root + "v1/ocpi/partners/{version}/{id}/register", PostPartnerRegister,   HTTPMethod.POST);
            AddHandler(HTTPPath.Root + "v1/ocpi/partners/{version}/{id}",          DeletePartner,         HTTPMethod.DELETE);

            AddHandler(HTTPPath.Root + "v1/ocpi/tokens",                           GetTokens,             HTTPMethod.GET);
            AddHandler(HTTPPath.Root + "v1/ocpi/tokens",                           PostToken,             HTTPMethod.POST);
            AddHandler(HTTPPath.Root + "v1/ocpi/tokens/{version}/{id}",            DeleteToken,           HTTPMethod.DELETE);

            AddHandler(HTTPPath.Root + "v1/ocpi/locations",                        request => GetRoamingData(request, "locations"),  HTTPMethod.GET);
            AddHandler(HTTPPath.Root + "v1/ocpi/tariffs",                          request => GetRoamingData(request, "tariffs"),    HTTPMethod.GET);
            AddHandler(HTTPPath.Root + "v1/ocpi/sessions",                         request => GetRoamingData(request, "sessions"),   HTTPMethod.GET);
            AddHandler(HTTPPath.Root + "v1/ocpi/cdrs",                             request => GetRoamingData(request, "cdrs"),       HTTPMethod.GET);

        }

        #endregion


        #region (private) GetOCPIConfiguration(Request)

        /// <summary>
        /// GET /api/v1/configuration/ocpi: who this EMSP is in OCPI, where its
        /// endpoints are, and how much its partners have sent.
        /// </summary>
        private Task<HTTPResponse> GetOCPIConfiguration(HTTPRequest Request)
        {

            if (!TryAuthorize(Request, Permission.Read(EMSPAccess.OCPI), false, out _, out var refused))
                return Task.FromResult(refused);

            return Task.FromResult(
                       JSONResponse(Request, HTTPStatusCode.OK, EMSP.OCPIConfigurationJSON())
                   );

        }

        #endregion


        #region (private) The roaming partners

        /// <summary>
        /// GET /api/v1/ocpi/partners: every roaming partner, over every
        /// version. The tokens travel along for whoever may manage partners.
        /// </summary>
        private Task<HTTPResponse> GetPartners(HTTPRequest Request)
        {

            if (!TryAuthorize(Request, Permission.Read(EMSPAccess.Partners), false, out var user, out var refused))
                return Task.FromResult(refused);

            var mayManage = EMSP.IsAllowed(user, [ Permission.Edit(EMSPAccess.Partners) ]);

            return Task.FromResult(
                       JSONResponse(Request, HTTPStatusCode.OK, EMSP.RemotePartiesJSON(IncludeSecrets: mayManage))
                   );

        }

        /// <summary>
        /// POST /api/v1/ocpi/partners with {"version", "countryCode",
        /// "partyId", "role", "name", "website", "ourToken", "theirToken",
        /// "versionsURL"}: add a roaming partner.
        /// </summary>
        /// <remarks>
        /// <para>
        /// An empty token of ours means "make one up", and it comes back in
        /// this response: the operator hands it to the partner, who registers
        /// with it. With the partner's own token and versions URL as well,
        /// this EMSP can start the peering itself - see
        /// <see cref="PostPartnerRegister"/>.
        /// </para>
        /// <para>
        /// A partner refused for what the request says gets 400; one the file
        /// of the partners could not take gets 500, and was not added.
        /// </para>
        /// </remarks>
        private async Task<HTTPResponse> PostPartner(HTTPRequest Request)
        {

            if (!TryAuthorize(Request, Permission.Edit(EMSPAccess.Partners), true, out var user, out var refused))
                return refused;

            if (!TryParseJSONObject(Request, out var json, out var errorResponse))
                return errorResponse;

            var result = await EMSP.AddRemotePartyAsync(json);

            if (!result.Success)
                return NotChanged(Request, HTTPStatusCode.BadRequest, result.Message, result.NotSaved);

            Log.Info($"'{user.Id}' added the roaming partner '{result.Data?.Value<String>("id")}'.", "ocpi", "partner", "web");

            var response = new JObject(
                               new JProperty("message",   result.Message),
                               new JProperty("partners",  EMSP.RemotePartiesJSON(IncludeSecrets: true))
                           );

            if (result.Data is not null)
                foreach (var property in result.Data.Properties())
                    response[property.Name] = property.Value;

            return JSONResponse(Request, HTTPStatusCode.Created, response);

        }

        /// <summary>
        /// POST /api/v1/ocpi/partners/{version}/{id}/register: start the
        /// peering with a partner that handed out its token and versions URL.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A POST that sends traffic to a host somebody named, and every step
        /// of it is in the log - so the Logs page of anybody watching shows
        /// the handshake as it happens.
        /// </para>
        /// <para>
        /// 502 where the partner did not go along, 500 where the file of the
        /// partners refused what it changed - both with the partners, as the
        /// page draws them again either way.
        /// </para>
        /// </remarks>
        private async Task<HTTPResponse> PostPartnerRegister(HTTPRequest Request)
        {

            if (!TryAuthorize(Request, Permission.Run (EMSPAccess.Partners), true, out var user, out var refused))
                return refused;

            if (!TryGetVersionAndId(Request, out var version, out var id, out var badRequest))
                return badRequest;

            Log.Info($"'{user.Id}' asked this EMSP to register with the roaming partner '{id}' (OCPI {version}).", "ocpi", "credentials", "partner", "web");

            var result = await EMSP.RegisterRemotePartyAsync(version, id);

            return JSONResponse(
                       Request,
                       result.Success  ? HTTPStatusCode.OK
                     : result.NotSaved ? HTTPStatusCode.InternalServerError
                     :                   HTTPStatusCode.BadGateway,
                       new JObject(
                           new JProperty("ok",        result.Success),
                           new JProperty("message",   result.Message),
                           new JProperty("partners",  EMSP.RemotePartiesJSON(IncludeSecrets: true))
                       )
                   );

        }

        /// <summary>
        /// DELETE /api/v1/ocpi/partners/{version}/{id}: forget a roaming
        /// partner.
        /// </summary>
        /// <remarks>
        /// A partner that is not there gets 404; one whose removal the file of
        /// the partners could not take gets 500, and is still there, its token
        /// still opening this EMSP.
        /// </remarks>
        private async Task<HTTPResponse> DeletePartner(HTTPRequest Request)
        {

            if (!TryAuthorize(Request, Permission.Edit(EMSPAccess.Partners), true, out var user, out var refused))
                return refused;

            if (!TryGetVersionAndId(Request, out var version, out var id, out var badRequest))
                return badRequest;

            var result = await EMSP.RemoveRemotePartyAsync(version, id);

            if (!result.Success)
                return NotChanged(Request, HTTPStatusCode.NotFound, result.Message, result.NotSaved);

            Log.Info($"'{user.Id}' removed the roaming partner '{id}' (OCPI {version}).", "ocpi", "partner", "web");

            // The partners as they are now, and what the removal said - of a
            // CPO's roots too, which go with the last entry of the CPO.
            var partners = EMSP.RemotePartiesJSON(IncludeSecrets: true);
            partners["message"] = result.Message;

            return JSONResponse(Request, HTTPStatusCode.OK, partners);

        }

        #endregion

        #region (private) The tokens of the customers

        /// <summary>
        /// GET /api/v1/ocpi/tokens: every token this EMSP issued.
        /// </summary>
        private Task<HTTPResponse> GetTokens(HTTPRequest Request)
        {

            if (!TryAuthorize(Request, Permission.Read(EMSPAccess.Tokens), false, out _, out var refused))
                return Task.FromResult(refused);

            return Task.FromResult(
                       JSONResponse(Request, HTTPStatusCode.OK, EMSP.TokensJSON())
                   );

        }

        /// <summary>
        /// POST /api/v1/ocpi/tokens with {"version", "uid", "type",
        /// "contractId", "issuer", "valid", "whitelist", "visualNumber",
        /// "language"}: issue a token.
        /// </summary>
        private async Task<HTTPResponse> PostToken(HTTPRequest Request)
        {

            if (!TryAuthorize(Request, Permission.Edit(EMSPAccess.Tokens), true, out var user, out var refused))
                return refused;

            if (!TryParseJSONObject(Request, out var json, out var errorResponse))
                return errorResponse;

            var result = await EMSP.AddTokenAsync(json);

            if (!result.Success)
                return ErrorJSON(Request, HTTPStatusCode.BadRequest, result.Message);

            Log.Info($"'{user.Id}' issued the token '{result.Data?.Value<String>("uid")}'.", "ocpi", "tokens", "web");

            return JSONResponse(
                       Request,
                       HTTPStatusCode.Created,
                       new JObject(
                           new JProperty("message",  result.Message),
                           new JProperty("uid",      result.Data?.Value<String>("uid")),
                           new JProperty("version",  result.Data?.Value<String>("version")),
                           new JProperty("tokens",   EMSP.TokensJSON())
                       )
                   );

        }

        /// <summary>
        /// DELETE /api/v1/ocpi/tokens/{version}/{id}: take a token away.
        /// </summary>
        private async Task<HTTPResponse> DeleteToken(HTTPRequest Request)
        {

            if (!TryAuthorize(Request, Permission.Edit(EMSPAccess.Tokens), true, out var user, out var refused))
                return refused;

            if (!TryGetVersionAndId(Request, out var version, out var id, out var badRequest))
                return badRequest;

            var result = await EMSP.RemoveTokenAsync(version, id);

            if (!result.Success)
                return ErrorJSON(Request, HTTPStatusCode.NotFound, result.Message);

            Log.Info($"'{user.Id}' took the token '{id}' away (OCPI {version}).", "ocpi", "tokens", "web");

            return JSONResponse(Request, HTTPStatusCode.OK, EMSP.TokensJSON());

        }

        #endregion

        #region (private) GetRoamingData(Request, Kind)

        /// <summary>
        /// GET /api/v1/ocpi/{locations|tariffs|sessions|cdrs}: what the
        /// partners pushed, over every version.
        /// </summary>
        private Task<HTTPResponse> GetRoamingData(HTTPRequest Request, String Kind)
        {

            if (!TryAuthorize(Request, Permission.Read(EMSPAccess.OCPI), false, out _, out var refused))
                return Task.FromResult(refused);

            return Task.FromResult(
                       JSONResponse(Request, HTTPStatusCode.OK, EMSP.RoamingDataJSON(Kind))
                   );

        }

        #endregion


        #region (private static) TryGetVersionAndId(Request, out Version, out Id, out ErrorResponse)

        /// <summary>
        /// The version and the identification out of the path, or the 400
        /// that says one of them was missing.
        /// </summary>
        private static Boolean TryGetVersionAndId(HTTPRequest       Request,
                                                  out String        Version,
                                                  out String        Id,
                                                  out HTTPResponse  ErrorResponse)
        {

            var parameters = Request.ParsedURLParameters;

            Version        = parameters.Length > 0 ? parameters[0].Trim() : "";
            Id             = parameters.Length > 1 ? parameters[1].Trim() : "";
            ErrorResponse  = default!;

            if (Version.Length == 0 || Id.Length == 0)
            {
                ErrorResponse = ErrorJSON(Request, HTTPStatusCode.BadRequest, "An OCPI version and an identification are required.");
                return false;
            }

            return true;

        }

        #endregion

    }

}
