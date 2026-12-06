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

using System.Text;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using org.GraphDefined.Vanaheimr.Hermod.HTTP;

using cloud.charging.open.protocols.WWCP.Node.Web;

#endregion

namespace cloud.charging.open.EMSP
{

    /// <summary>
    /// The sign-in with an account key: POST /api/v1/auth/key/challenge for
    /// a challenge, POST /api/v1/auth/key/login with its signed answer - as
    /// CBOR (application/cose or application/cbor), or in JSON as
    /// {"request": "&lt;base64&gt;"}. Answered as the HTTPExt API answers a
    /// sign-in with a password: the account as /ext/auth/me has it, and the
    /// two cookies of its session.
    /// </summary>
    public partial class EMSPHTTPAPI
    {

        #region (private) RegisterKeyLoginRoutes()

        private void RegisterKeyLoginRoutes()
        {
            AddHandler(HTTPPath.Root + "v1/auth/key/challenge",  PostKeyLoginChallenge,  HTTPMethod.POST);
            AddHandler(HTTPPath.Root + "v1/auth/key/login",      PostKeyLogin,           HTTPMethod.POST);
        }

        #endregion


        #region (private) PostKeyLoginChallenge(Request)

        /// <summary>
        /// POST /api/v1/auth/key/challenge: a challenge to sign in with an
        /// account key, good once and for a minute - asked for by anybody.
        /// </summary>
        private Task<HTTPResponse> PostKeyLoginChallenge(HTTPRequest Request)
        {

            if (RefuseCrossSite(Request) is HTTPResponse crossSite)
                return Task.FromResult(crossSite);

            var challenge = EMSP.NewKeyLoginChallenge(ClientOf(Request), out var refusal);

            return Task.FromResult(
                       challenge is not null
                           ? JSONResponse(Request, HTTPStatusCode.OK, challenge)
                           : ErrorJSON   (Request, HTTPStatusCode.TooManyRequests, refusal ?? "No challenge now.")
                   );

        }

        #endregion

        #region (private) PostKeyLogin(Request)

        /// <summary>
        /// POST /api/v1/auth/key/login: the signed answer to a challenge,
        /// and the account of the key signed in.
        /// </summary>
        private async Task<HTTPResponse> PostKeyLogin(HTTPRequest Request)
        {

            if (RefuseCrossSite(Request) is HTTPResponse crossSite)
                return crossSite;

            Byte[] bytes;

            if (Request.ContentType?.MediaType is "application/cose" or "application/cbor")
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
                    bytes = [];
                }

            }

            if (bytes.Length == 0 || bytes.Length > MaxTicketMessageSize)
                return ErrorJSON(Request, HTTPStatusCode.BadRequest, $"A 'request' is required: the signed answer to the challenge, a COSE_Sign of {MaxTicketMessageSize} bytes at the most, in Base64.");

            var result = await EMSP.KeyLoginAsync(bytes, ClientOf(Request), Request.EventTrackingId);

            if (!result.Success)
                return ErrorJSON(Request, result.StatusCode, result.Error ?? "Not signed in.");

            var extAPI   = EMSP.ExtAPI;
            var user     = result.User!;
            var session  = result.Session!;

            return new HTTPResponse.Builder(Request) {
                       HTTPStatusCode  = HTTPStatusCode.OK,
                       ContentType     = HTTPContentType.Application.JSON_UTF8,
                       Content         = Encoding.UTF8.GetBytes(extAPI.MeJSON(user, session).ToString(Formatting.None)),
                       CacheControl    = "no-store",
                       SetCookie       = HTTPCookies.Parse(
                                             String.Concat(extAPI.CookieName,
                                                           extAPI.GenerateCookieUserData(user),
                                                           extAPI.GenerateCookieSettings(session.ExpiresAt, Request)),
                                             String.Concat(extAPI.SessionCookieName, "=", session.Token.ToString(),
                                                           extAPI.GenerateCookieSettings(session.ExpiresAt, Request),
                                                           "; HttpOnly")
                                         )
                   }.WithCommonSecurityHeaders().AsImmutable;

        }

        #endregion

        #region (private static) ClientOf(Request)

        /// <summary>
        /// Whom a request is counted against: the address it came from.
        /// </summary>
        private static String ClientOf(HTTPRequest Request)
            => Request.RemoteSocket.IPAddress.ToString();

        #endregion

    }

}
