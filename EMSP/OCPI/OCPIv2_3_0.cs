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

using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

using Newtonsoft.Json.Linq;

using org.GraphDefined.Vanaheimr.Illias;

using cloud.charging.open.protocols.OCPI;
using cloud.charging.open.protocols.OCPI.Node;
using cloud.charging.open.protocols.OCPI.Transport;
using cloud.charging.open.protocols.WWCP.NetworkingNode;
using cloud.charging.open.protocols.WWCP.Node.Connections;
using cloud.charging.open.protocols.WWCP.Node.Logging;

using V = cloud.charging.open.protocols.OCPIv2_3_0;

#endregion

namespace cloud.charging.open.EMSP.OCPI
{

    /// <summary>
    /// OCPI 2.3.0, as this EMSP speaks it.
    /// </summary>
    /// <remarks>
    /// The same registration and token handling as 2.2.1; what the partners
    /// push is kept in the Common API in this version, which is also where
    /// the events about it come from. The library keeps the data of a CPO
    /// that pushes here apart from this EMSP's own parties, so its locations,
    /// sessions and charge detail records are taken as on 2.2.1, and the
    /// version details name the EMSP modules alone.
    /// </remarks>
    public sealed class OCPIv2_3_0 : OCPIVersion
    {

        #region Data

        private readonly V.CommonAPI     commonAPI;
        private readonly V.EMSP_HTTPAPI  emspAPI;
        private readonly OCPICatchUp     catchUp;

        /// <summary>
        /// The tokens that were taken away here, as they were at last: valid no
        /// more. A CPO that had no line then is told once it has. Known until
        /// this EMSP ends.
        /// </summary>
        private readonly ConcurrentDictionary<Token_Id, V.Token>  goneTokens   = new ();

        #endregion

        #region Properties

        public override Version_Id  Id
            => V.Version.Id;

        /// <summary>
        /// The library's Common API for this version.
        /// </summary>
        public V.CommonAPI     CommonAPI
            => commonAPI;

        /// <summary>
        /// The library's EMSP API for this version.
        /// </summary>
        public V.EMSP_HTTPAPI  EMSPAPI
            => emspAPI;

        #endregion

        #region Constructor(s)

        public OCPIv2_3_0(EMSP           EMSP,
                          CommonHTTPAPI  BaseAPI,
                          String         Directory)

            : base(EMSP)

        {

            commonAPI = new V.CommonAPI(

                            OurPartyData:              [
                                                           new V.PartyData(
                                                               EMSP.PartyId,
                                                               Role.EMSP,
                                                               EMSP.BusinessDetails,
                                                               EMSP.OCPI.AllowDowngrades
                                                           )
                                                       ],
                            DefaultPartyId:            EMSP.PartyId,

                            BaseAPI:                   BaseAPI,
                            AdditionalURLPathPrefix:   EMSP.ExtAPI.RootPath,

                            HTTPServerName:            $"OpenChargingCloud EMSP v{EMSP.Version}",
                            HTTPServiceName:           $"OpenChargingCloud EMSP v{EMSP.Version}",

                            LoggingPath:               Directory,
                            DisableLogging:            true

                        );

            emspAPI   = new V.EMSP_HTTPAPI(

                            CommonAPI:                 commonAPI,
                            AllowDowngrades:           EMSP.OCPI.AllowDowngrades,

                            HTTPServerName:            $"OpenChargingCloud EMSP v{EMSP.Version}",
                            HTTPServiceName:           $"OpenChargingCloud EMSP v{EMSP.Version}",

                            LoggingPath:               Directory,
                            DisableLogging:            true

                        );

            // What goes beside a start or a stop with a charging ticket: see
            // StartSession and StopSession.
            commonAPI.CustomStartSessionCommandSerializer  = (command, json) => WithBeside(command.AuthorizationReference?.ToString(), json);
            commonAPI.CustomStopSessionCommandSerializer   = (command, json) => WithBeside(command.SessionId.ToString(),               json);

            // The token of such a start, good at its EVSE alone.
            emspAPI.OnLocalTokenAuthorization             += (from, to, tokenStatus, locationReference, cancellationToken)
                                                                 => Task.FromResult(EMSP.AuthorizeTicketStart(Label, tokenStatus.Token.Id, from, locationReference));

            // A charging ticket shown at a station: its id is none of the tokens.
            emspAPI.OnUnknownTokenAuthorization           += (from, to, tokenId, tokenType, locationReference, beside, cancellationToken)
                                                                 => Task.FromResult(AuthorizeTicket(from, to, tokenId, tokenType, locationReference, beside));

            // Whoever is reached over a line is told what it has not taken yet
            // once its line is up.
            catchUp   = new OCPICatchUp(
                            LinesToTheCPOs,
                            CatchUp,
                            (partner, exception) => EMSP.Log.Exception(exception, $"OCPI {Label}: '{(partner.Length > 0 ? partner : "the CPOs")}' could not be told what is new", "ocpi", "tokens", "partner"),
                            EMSP.TimeProvider
                        );

            WireEvents();

        }

        #endregion


        #region (private) AuthorizeTicket(From, To, TokenId, Type, Where, Beside)

        /// <summary>
        /// What this EMSP says of a charging ticket shown at a station, as this
        /// version writes it - or null, where the token names no ticket.
        /// </summary>
        private V.EMSP_HTTPAPI.TokenAuthorization? AuthorizeTicket(Party_Idv3?         From,
                                                                   Party_Idv3          To,
                                                                   Token_Id            TokenId,
                                                                   TokenType           Type,
                                                                   LocationReference?  Where,
                                                                   JObject?            Beside)
        {

            if (EMSP.AuthorizeTicketAtStation(this, TokenId, Type, From, Where, Beside) is not TicketAuthorization answer)
                return null;

            return new V.EMSP_HTTPAPI.TokenAuthorization(
                       new V.AuthorizationInfo(
                           answer.Allowed,
                           new V.Token(
                               To.CountryCode,
                               To.PartyId,
                               TokenId,
                               Type,
                               Contract_Id.Parse(answer.TicketId),
                               EMSP.BusinessDetails.Name,
                               answer.IsAllowed,
                               WhitelistType.NEVER
                           ),
                           Where,
                           answer.AuthRef is String authRef
                               ? AuthorizationReference.Parse(authRef)
                               : null,
                           new DisplayText(
                               Languages.en,
                               answer.Why ?? "Charging allowed!"
                           )
                       ),
                       null
                   );

        }

        #endregion

        #region (private) WireEvents()

        private void WireEvents()
        {

            var log = EMSP.Log;

            commonAPI.OnPostCredentialsResponse   += new V.OCPIResponseLogHandler((timestamp, api, request, response, cancellationToken) => {
                LogHandshake("registered with", request, response);
                return Task.CompletedTask;
            });

            commonAPI.OnPutCredentialsResponse    += new V.OCPIResponseLogHandler((timestamp, api, request, response, cancellationToken) => {
                LogHandshake("renewed its registration with", request, response);
                return Task.CompletedTask;
            });

            commonAPI.OnDeleteCredentialsResponse += new V.OCPIResponseLogHandler((timestamp, api, request, response, cancellationToken) => {
                LogHandshake("unregistered from", request, response);
                return Task.CompletedTask;
            });

            // A line the file of the partners refused: the change is taken
            // back - or, a registration a partner accepted, kept and written
            // down later. The file, why and the command; not the line, which
            // holds tokens. Told under the library's lock, so it only logs.
            commonAPI.OnRemotePartyNotSaved += (timestamp, command, fileName, exception) => {
                log.Exception(exception, $"OCPI {Label}: '{fileName}' could not be written ({command})", "ocpi", "files");
                return Task.CompletedTask;
            };

            commonAPI.OnLocationAdded           += location => { LogReceived("location",             location.Id.ToString(), location.CountryCode, location.PartyId, "added");   return Task.CompletedTask; };
            commonAPI.OnLocationChanged          += location => { LogReceived("location",             location.Id.ToString(), location.CountryCode, location.PartyId, "changed"); return Task.CompletedTask; };
            commonAPI.OnTariffAdded              += tariff   => { LogReceived("tariff",               tariff.  Id.ToString(), tariff.  CountryCode, tariff.  PartyId, "added");   return Task.CompletedTask; };
            commonAPI.OnTariffChanged            += tariff   => { LogReceived("tariff",               tariff.  Id.ToString(), tariff.  CountryCode, tariff.  PartyId, "changed"); return Task.CompletedTask; };
            commonAPI.OnSessionAdded             += session  => { LogReceived("charging session",     session. Id.ToString(), session. CountryCode, session. PartyId, "added");   return Task.CompletedTask; };
            commonAPI.OnChargeDetailRecordAdded  += cdr      => { LogReceived("charge detail record", cdr.     Id.ToString(), cdr.     CountryCode, cdr.     PartyId, "added");   return EMSP.TicketCDRAddedAsync(WithVersion(cdr.ToJSON())); };


            void LogHandshake(String What, V.OCPIRequest Request, V.OCPIResponse Response)
            {

                var who     = Request.RemoteParty?.Id.ToString() ?? $"somebody at {Request.HTTPRequest.RemoteSocket}";
                var worked  = Response.StatusCode == StatusCode.Success;

                if (EMSP.OCPI.Logging?.Requests == false && worked)
                    return;

                log.Log(
                    worked ? LogLevel.Notice : LogLevel.Warning,
                    worked
                        ? $"The roaming partner {who} {What} this EMSP (OCPI 2.3.0)."
                        : $"The roaming partner {who} tried to {What.Split(' ')[0]} this EMSP and was answered {Response.StatusCode}: {Response.StatusMessage} (OCPI 2.3.0).",
                    "ocpi", "credentials", "partner"
                );

            }

            void LogReceived(String What, String Id, CountryCode CountryCode, Party_Id PartyId, String How)
            {

                if (EMSP.OCPI.Logging?.Requests == false)
                    return;

                log.Info(
                    $"The {What} '{Id}' of {CountryCode}-{PartyId} was {How} (OCPI 2.3.0).",
                    "ocpi", What.Contains("session") ? "sessions" : What.Contains("record") ? "cdrs" : What.Contains("tariff") ? "tariffs" : "locations", "partner"
                );

            }

        }

        #endregion


        #region Roaming partners

        public override IEnumerable<RemotePartySummary> RemoteParties

            => commonAPI.RemoteParties.Select(party => {

                   var roles = party.Roles.ToArray();
                   var role  = roles.Length > 0 ? roles[0] : (CredentialsRole?) null;

                   return Summarize(
                              party,
                              role?.PartyId.CountryCode ?? party.Id.CountryCode,
                              role?.PartyId.PartyId     ?? party.Id.PartyId,
                              role?.Role                ?? party.Id.Role,
                              role?.BusinessDetails     ?? new BusinessDetails(party.Id.ToString())
                          );

               });


        public override IEnumerable<RemoteParty_Id> UnsavedRemoteParties
            => commonAPI.UnsavedRemoteParties;


        public override async Task<OCPIOperationResult> AddRemoteParty(RemotePartySpec Spec)
        {

            var roles = new[] {
                            new CredentialsRole(
                                Spec.CountryCode,
                                Spec.PartyId,
                                Spec.Role,
                                new BusinessDetails(Spec.Name, Spec.Website),
                                AllowDowngrades: false
                            )
                        };

            var result = Spec.CanRegister

                             ? await commonAPI.AddRemoteParty(
                                         Id:                                Spec.Id,
                                         CredentialsRoles:                  roles,
                                         LocalAccessToken:                  Spec.OurToken,
                                         RemoteVersionsURL:                 Spec.TheirVersionsURL!.Value,
                                         RemoteAccessToken:                 Spec.TheirToken!.Value,
                                         RemoteAccessTokenBase64Encoding:   true,
                                         LocalAccessStatus:                 AccessStatus.ALLOWED,
                                         RemoteStatus:                      RemoteAccessStatus.ONLINE,
                                         Status:                            PartyStatus.ENABLED
                                     )

                             : await commonAPI.AddRemoteParty(
                                         Id:                                Spec.Id,
                                         CredentialsRoles:                  roles,
                                         LocalAccessToken:                  Spec.OurToken,
                                         LocalAccessStatus:                 AccessStatus.ALLOWED,
                                         Status:                            PartyStatus.ENABLED
                                     );

            return result.IsSuccess
                       ? OCPIOperationResult.Ok($"The roaming partner '{Spec.Id}' was added on OCPI {Label}.")
                       : OCPIOperationResult.Failed(
                             result.ErrorResponse ?? "The library declined to add the roaming partner and did not say why.",
                             result.NotSaved
                         );

        }


        public override async Task<OCPIOperationResult> RemoveRemoteParty(RemoteParty_Id Id)
        {

            var result = await commonAPI.TryRemoveRemoteParty(Id);

            return result.IsSuccess
                       ? OCPIOperationResult.Ok($"The roaming partner '{Id}' was removed from OCPI {Label}.")
                       : OCPIOperationResult.Failed(
                             result.ErrorResponse ?? "The library declined to remove the roaming partner and did not say why.",
                             result.NotSaved
                         );

        }


        public override async Task<OCPIOperationResult> Register(RemoteParty_Id Id)
        {

            if (!commonAPI.TryGetRemoteParty(Id, out var party))
                return OCPIOperationResult.Failed($"There is no roaming partner '{Id}' on OCPI 2.3.0.");

            if (!MayUseHTTPS(Id))
                return OCPIOperationResult.Failed($"OCPI is spoken to '{Id}' over a WebSocket or SSH alone, as the configuration of this EMSP says: there is nothing to register over HTTPS.");

            var client = emspAPI.GetCPOClient(party, AllowCachedClients: false);

            if (client is null)
                return OCPIOperationResult.Failed($"'{Id}' has not handed out a token and a versions URL, so there is nowhere to send this EMSP's credentials.");

            var result = await client.TryRegister();

            var outcome = DescribeRegistration(
                       Id,
                       result.Response.StatusCode,
                       result.Response.StatusMessage,
                       result.Response.Data is not null,
                       result.NotSaved,
                       result.Reason
                          );

            // Registered: now the partner can be told this EMSP's tokens.
            if (outcome.Success)
                await PushAllTokens();

            return outcome;

        }

        #endregion

        #region Tokens

        public override IEnumerable<JObject> Tokens

            => commonAPI.GetTokenStatus().
                         Select(tokenStatus => WithVersion(
                                                   tokenStatus.Token.ToJSON(),
                                                   new JProperty("status", tokenStatus.Status.ToString())
                                               ));


        public override Boolean HasToken(Token_Id Id)
            => commonAPI.TryGetTokenStatus(EMSP.PartyId, Id, out _);


        public override async Task<String?> AddToken(TokenSpec Spec)
        {

            if (!Contract_Id.TryParse(Spec.ContractId, out var contractId))
                return $"'{Spec.ContractId}' is not a contract identification.";

            var result = await commonAPI.AddToken(
                                   new V.Token(
                                       EMSP.PartyId.CountryCode,
                                       EMSP.PartyId.PartyId,
                                       Spec.Id,
                                       Spec.Type,
                                       contractId,
                                       Spec.Issuer,
                                       Spec.IsValid,
                                       Spec.Whitelist,
                                       Spec.VisualNumber,
                                       UILanguage:  Spec.Language
                                   ),
                                   AllowedType.ALLOWED
                               );

            if (!result.IsSuccess)
                return result.ErrorResponse ?? "The library declined to add the token and did not say why.";

            goneTokens.TryRemove(Spec.Id, out _);

            await PushToPartners(Spec.Id);

            return null;

        }


        public override async Task<Boolean> RemoveToken(Token_Id Id)
        {

            // OCPI has no way to take a token back from a partner: they are
            // told that it is not valid any more, before it is gone here.
            await SetTokenValid(Id, false);

            // Whoever could not be told now is told later. A CPO that has to ask
            // before every use need not be: it is answered that nobody knows it.
            if (commonAPI.TryGetTokenStatus(EMSP.PartyId, Id, out var tokenStatus) &&
                !tokenStatus.Token.IsValid &&
                 tokenStatus.Token.WhitelistType != WhitelistType.NEVER)
            {
                goneTokens[Id] = tokenStatus.Token;
            }
            else
                catchUp.Forget($"token {Id}");

            var result = await commonAPI.RemoveToken(EMSP.PartyId, Id);

            return result.IsSuccess;

        }


        public override async Task<String?> SetTokenValid(Token_Id Id, Boolean IsValid)
        {

            if (!commonAPI.TryGetTokenStatus(EMSP.PartyId, Id, out var tokenStatus))
                return $"There is no token '{Id}' on OCPI {Label}.";

            var token  = tokenStatus.Token;

            // A new LastUpdated, because the library takes an update that is
            // not newer than what it holds for a downgrade and declines it.
            var result = await commonAPI.UpdateToken(
                                   new V.Token(
                                       token.CountryCode,
                                       token.PartyId,
                                       token.Id,
                                       token.Type,
                                       token.ContractId,
                                       token.Issuer,
                                       IsValid,
                                       token.WhitelistType,
                                       token.VisualNumber,
                                       token.GroupId,
                                       token.UILanguage,
                                       token.DefaultProfile,
                                       token.EnergyContract,
                                       token.Created,
                                       Timestamp.Now
                                   ),
                                   IsValid ? AllowedType.ALLOWED : AllowedType.BLOCKED
                               );

            if (!result.IsSuccess)
                return result.ErrorResponse ?? "The library declined to change the token and did not say why.";

            await PushToPartners(Id);

            return null;

        }

        #endregion

        #region (private) LinesToTheCPOs() / CatchUp(Partner, Line)

        /// <summary>
        /// The lines to CPOs that are up now, each by the party it is of - or by
        /// the name it is reached by, where it names none.
        /// </summary>
        private IEnumerable<(String Partner, OCPIMessageLine Line)> LinesToTheCPOs()
        {

            if (EMSP.Connections is not { } connections)
                yield break;

            var messaging  = EMSP.OCPINetworkingNode.Messaging;
            var seen       = new HashSet<String>(StringComparer.Ordinal);

            foreach (var connection in connections.Connections.
                                                   Where(connection => connection.ConnectionType == ConnectionType.CPO &&
                                                                       connection.OCPIVersion    == Label).
                                                   ToArray())
            {

                var destination  = OCPIPartnerLines.DestinationOf(messaging, connection);
                var partner      = OCPIPartnerLines.PartyOf(connection)?.Id.ToString() ?? destination.ToString();

                if (messaging.LineTo(destination) is { } line &&
                    line.Version == Label                     &&
                    MayUse(connection)                        &&
                    seen.Add(partner))
                {
                    yield return (partner, line);
                }

            }

        }

        /// <summary>
        /// Tell a CPO over its line what it has not taken yet: the tokens of this
        /// EMSP, and those that were taken away.
        /// </summary>
        /// <returns>Whether it has everything now.</returns>
        private async Task<Boolean> CatchUp(String           Partner,
                                            OCPIMessageLine  Line)
        {

            foreach (var id in commonAPI.GetTokenStatus().Select(tokenStatus => tokenStatus.Token.Id).Concat(goneTokens.Keys).Distinct().ToArray())
            {

                // As it is when its turn comes, and not as it was at the first.
                var token = commonAPI.GetTokenStatus().FirstOrDefault(tokenStatus => tokenStatus.Token.Id == id)?.Token
                                ?? goneTokens.GetValueOrDefault(id);

                if (token is null || catchUp.HasTaken(Partner, $"token {id}", token.LastUpdated))
                    continue;

                // One that is not taken now for want of a line, or of a partner
                // at the far end, speaks for the rest.
                if (!await TellOverTheLine(token, Partner, Line))
                    return false;

            }

            return true;

        }

        /// <summary>
        /// This EMSP ends: nobody is told anything on its own any more.
        /// </summary>
        public override void StopTelling()
            => catchUp.Dispose();

        #endregion

        #region (private) TellOverTheLine(Token, Partner, Line)

        /// <summary>
        /// Send a token to a CPO over its line - the message PutToken -, and
        /// remember that it took it: false, where it is worth another try.
        /// </summary>
        private async Task<Boolean> TellOverTheLine(V.Token          Token,
                                                    String           Partner,
                                                    OCPIMessageLine  Line)
        {

            try
            {

                var result = await V.TokenMessages.SendPutToken(
                                       EMSP.OCPINetworkingNode.Messaging,
                                       Line.FarEnd,
                                       Token
                                   );

                if (result.IsAnswer)
                    EMSP.Log.Info   ($"The token '{Token.Id}' was sent to '{Partner}' over {Line.Subprotocol} on OCPI {Label}.", "ocpi", "tokens", "partner");
                else
                    EMSP.Log.Warning($"The token '{Token.Id}' was not taken by '{Partner}' over {Line.Subprotocol} on OCPI {Label}: {$"{result.ErrorCode} {result.Description}".Trim()}", "ocpi", "tokens", "partner");

                if (OCPICatchUp.IsWorthAnotherTry(result))
                    return false;

                catchUp.Taken(Partner, $"token {Token.Id}", Token.LastUpdated);

                return true;

            }
            catch (Exception e)
            {
                EMSP.Log.Warning($"The token '{Token.Id}' could not be sent to '{Partner}' over {Line.Subprotocol} on OCPI {Label}: {e.Message}", "ocpi", "tokens", "partner");
                return false;
            }

        }

        #endregion

        #region (private) PushToPartners(Id) / PushAllTokens()

        /// <summary>
        /// Send a token of this EMSP to every roaming partner there is a way
        /// to: a CPO has to know a card before a driver holds it against one
        /// of its charging stations.
        /// </summary>
        /// <remarks>
        /// Tokens were issued, blocked and taken away here, and no partner
        /// ever heard of it: the library has the PUT of the OCPI tokens module
        /// for a CPO, and nothing called it. A partner that cannot be reached,
        /// or declines the token, is said in the log and does not undo what
        /// was done here: it is sent everything again when it is registered
        /// with, what it has not taken when its line is up, and each token
        /// again whenever it changes.
        ///
        /// Over the CPO's line of OCPI, a WebSocket or SSH, where it is
        /// connected so, and over HTTP otherwise.
        /// </remarks>
        private async Task PushToPartners(Token_Id Id)
        {

            if (commonAPI.GetTokenStatus().FirstOrDefault(tokenStatus => tokenStatus.Token.Id == Id) is not { } status)
                return;

            foreach (var (partner, line) in LinesToTheCPOs().ToArray())
                if (!await TellOverTheLine(status.Token, partner, line))
                    catchUp.Missed(partner);

            foreach (var party in commonAPI.RemoteParties.ToArray())
            {

                // Told over its line.
                if (LineTo(party.Id) is not null)
                    continue;

                var client = HTTPClientTo(party.Id);

                // No token and no versions URL of theirs yet, or none to be used:
                // nowhere to send it.
                if (client is null)
                    continue;

                try
                {

                    var response = await client.PutToken(status.Token);

                    if (response.StatusCode == protocols.OCPI.StatusCode.Success)
                        EMSP.Log.Info   ($"The token '{Id}' was sent to '{party.Id}' over HTTP on OCPI {Label}.", "ocpi", "tokens", "partner");
                    else
                        EMSP.Log.Warning($"The token '{Id}' was not taken by '{party.Id}' over HTTP on OCPI {Label}: {response.StatusCode} {response.StatusMessage}", "ocpi", "tokens", "partner");

                }
                catch (Exception e)
                {
                    EMSP.Log.Warning($"The token '{Id}' could not be sent to '{party.Id}' over HTTP on OCPI {Label}: {e.Message}", "ocpi", "tokens", "partner");
                }

            }

        }

        /// <summary>
        /// Send every token of this EMSP to its roaming partners: after a
        /// registration, which is when a partner first can be told.
        /// </summary>
        private async Task PushAllTokens()
        {
            foreach (var id in commonAPI.GetTokenStatus().Select(tokenStatus => tokenStatus.Token.Id).ToArray())
                await PushToPartners(id);
        }

        #endregion

        #region What the partners sent

        public override IEnumerable<JObject> Locations
            => commonAPI.GetLocations().Select(location => WithVersion(location.ToJSON()));

        public override IEnumerable<JObject> Tariffs
            => commonAPI.GetTariffs().  Select(tariff   => WithVersion(tariff.  ToJSON()));

        public override IEnumerable<JObject> Sessions
            => commonAPI.GetSessions(). Select(session  => WithVersion(session. ToJSON()));

        public override IEnumerable<JObject> CDRs
            => commonAPI.GetCDRs().     Select(cdr      => WithVersion(cdr.     ToJSON()));

        #endregion

        #region Starts and stops with a charging ticket

        public override Boolean CarriesTicketStarts
            => true;


        public override async Task<CommandAnswer> StartSession(EVSEPlace  Place,
                                                               Token_Id   Token,
                                                               String     AuthRef,
                                                               String     CommandId,
                                                               JObject    Beside)
        {

            var token = new V.Token(
                            EMSP.PartyId.CountryCode,
                            EMSP.PartyId.PartyId,
                            Token,
                            TokenType.APP_USER,
                            Contract_Id.Parse(Token.ToString()),
                            EMSP.BusinessDetails.Name,
                            true,
                            WhitelistType.NEVER
                        );

            // Over the line of OCPI to the CPO, where it is connected so.
            if (LineTo(Place.Partner) is (var destination, var line))
            {

                besideCommands[AuthRef] = Beside;

                try
                {

                    var result = await emspAPI.StartSessionOverTheLine(
                                           EMSP.OCPINetworkingNode.Messaging,
                                           destination,
                                           token,
                                           Location_Id.Parse(Place.Location),
                                           EVSE_UId.   Parse(Place.EVSEUId),
                                           AuthorizationReference:  AuthorizationReference.Parse(AuthRef),
                                           CommandId:               Command_Id.Parse(CommandId)
                                       );

                    return Answered(Place.Partner.ToString(), $"start over {line.Subprotocol}", result.ErrorCode ?? "", result.Description, result.Data?.Result.ToString());

                }
                finally
                {
                    besideCommands.TryRemove(AuthRef, out _);
                }

            }

            var client = HTTPClientTo(Place.Partner);

            if (client is null)
                return new CommandAnswer(false, NoWayTo(Place.Partner));

            besideCommands[AuthRef] = Beside;

            try
            {

                var response = await client.StartSession(
                                         token,
                                         Location_Id.Parse(Place.Location),
                                         EVSE_UId.   Parse(Place.EVSEUId),
                                         AuthorizationReference: AuthorizationReference.Parse(AuthRef),
                                         CommandId:              Command_Id.Parse(CommandId)
                                     );

                return Answered(Place.Partner.ToString(), "start", response.StatusCode.ToString(), response.StatusMessage, response.Data?.Result.ToString());

            }
            finally
            {
                besideCommands.TryRemove(AuthRef, out _);
            }

        }


        public override async Task<CommandAnswer> StopSession(RemoteParty_Id  Partner,
                                                              String          SessionId,
                                                              String          CommandId,
                                                              JObject         Beside)
        {

            // Over the line of OCPI to the CPO, where it is connected so.
            if (LineTo(Partner) is (var destination, var line))
            {

                besideCommands[SessionId] = Beside;

                try
                {

                    var result = await emspAPI.StopSessionOverTheLine(
                                           EMSP.OCPINetworkingNode.Messaging,
                                           destination,
                                           Session_Id.Parse(SessionId),
                                           Command_Id.Parse(CommandId)
                                       );

                    return Answered(Partner.ToString(), $"stop over {line.Subprotocol}", result.ErrorCode ?? "", result.Description, result.Data?.Result.ToString());

                }
                finally
                {
                    besideCommands.TryRemove(SessionId, out _);
                }

            }

            var client = HTTPClientTo(Partner);

            if (client is null)
                return new CommandAnswer(false, NoWayTo(Partner));

            besideCommands[SessionId] = Beside;

            try
            {

                var response = await client.StopSession(Session_Id.Parse(SessionId), CommandId: Command_Id.Parse(CommandId));

                return Answered(Partner.ToString(), "stop", response.StatusCode.ToString(), response.StatusMessage, response.Data?.Result.ToString());

            }
            finally
            {
                besideCommands.TryRemove(SessionId, out _);
            }

        }



        public override async Task<CommandAnswer> UnlockConnector(RemoteParty_Id  Partner,
                                                                  String          Location,
                                                                  String          EVSEUId,
                                                                  String          ConnectorId,
                                                                  String          CommandId)
        {

            // Over the line of OCPI to the CPO, where it is connected so.
            if (LineTo(Partner) is (var destination, var line))
            {

                var result = await emspAPI.UnlockConnectorOverTheLine(
                                       EMSP.OCPINetworkingNode.Messaging,
                                       destination,
                                       Location_Id. Parse(Location),
                                       EVSE_UId.    Parse(EVSEUId),
                                       Connector_Id.Parse(ConnectorId),
                                       Command_Id.  Parse(CommandId)
                                   );

                return Answered(Partner.ToString(), $"unlock over {line.Subprotocol}", result.ErrorCode ?? "", result.Description, result.Data?.Result.ToString());

            }

            var client = HTTPClientTo(Partner);

            if (client is null)
                return new CommandAnswer(false, NoWayTo(Partner));

            var response = await client.UnlockConnector(
                                     Location_Id. Parse(Location),
                                     EVSE_UId.    Parse(EVSEUId),
                                     Connector_Id.Parse(ConnectorId),
                                     CommandId: Command_Id.Parse(CommandId)
                                 );

            return Answered(Partner.ToString(), "unlock", response.StatusCode.ToString(), response.StatusMessage, response.Data?.Result.ToString());

        }


        /// <summary>
        /// The line of OCPI of this version to a CPO, and the name it is reached
        /// by: one that names the CPO's party - or else, of the connections to
        /// CPOs this EMSP makes, which name no party at the far end, as a
        /// connection of OCPI names no node there, the one line there is, where
        /// the CPO is the one partner it could be of. Null, where there is none,
        /// or it is not certain whose it is: a command must not reach another CPO.
        /// </summary>
        /// <param name="Partner">The CPO.</param>
        private (NetworkingNode_Id Destination, OCPIMessageLine Line)? LineTo(RemoteParty_Id Partner)
        {

            if (EMSP.Connections is not { } connections    ||
                Partner.AsPartyId() is not { } party       ||
                !EMSP.OCPITransports.MayUseLines(party))
            {
                return null;
            }

            var messaging = EMSP.OCPINetworkingNode.Messaging;

            if (OCPIPartnerLines.LineTo(messaging, connections.Connections, party, Label) is { } named)
                return named;

            var unnamed = connections.Connections.
                              Where (connection => connection.ConnectionType == ConnectionType.CPO &&
                                                   !connection.Inbound                            &&
                                                   connection.OCPIVersion == Label                &&
                                                   OCPIPartnerLines.PartyOf(connection) is null).
                              Select(connection => OCPIPartnerLines.DestinationOf(messaging, connection)).
                              Select(destination => (Destination: destination, Line: messaging.LineTo(destination))).
                              Where (line => line.Line?.Version == Label).
                              ToArray();

            return unnamed.Length == 1 && TheUnnamedCPO() == party
                       ? (unnamed[0].Destination, unnamed[0].Line!)
                       : null;

        }

        /// <summary>
        /// The CPO at the far end of a line that names none: the one partner that
        /// has no line of its own. Null, where there are more, as each of them
        /// could be there.
        /// </summary>
        private Party_Idv3? TheUnnamedCPO()
        {

            if (EMSP.Connections is not { } connections)
                return null;

            var messaging   = EMSP.OCPINetworkingNode.Messaging;

            var candidates  = commonAPI.RemoteParties.
                                  Select(remoteParty => remoteParty.Id.AsPartyId()).
                                  OfType<Party_Idv3>().
                                  Distinct().
                                  Where (candidate => OCPIPartnerLines.LineTo(messaging, connections.Connections, candidate, Label) is null).
                                  ToArray();

            return candidates.Length == 1
                       ? candidates[0]
                       : null;

        }

        /// <summary>
        /// The only CPO this EMSP knows on this version, as a partner or by a
        /// connection that names it. Stricter than <see cref="TheUnnamedCPO"/>:
        /// what comes over a line may change what belongs to that CPO, and a
        /// second one could be at its far end.
        /// </summary>
        public override OCPIParty?  TheOnlyCPO
        {
            get
            {

                var partners  = commonAPI.RemoteParties.
                                    Select(remoteParty => remoteParty.Id.AsPartyId());

                var named     = (EMSP.Connections?.Connections ?? []).
                                    Where (connection  => connection.OCPIVersion == Label).
                                    Select(connection  => OCPIPartnerLines.PartyOf(connection)?.Id);

                var known     = partners.Concat(named).
                                    OfType<Party_Idv3>().
                                    Distinct().
                                    ToArray();

                return known.Length == 1
                           ? new OCPIParty(known[0], Role.CPO)
                           : null;

            }
        }

        /// <summary>
        /// Whether OCPI may be spoken over a connection to a CPO: as said for the
        /// CPO at its far end, or for all where nobody knows which one that is.
        /// </summary>
        private Boolean MayUse(ConnectionEntry Connection)

            => (OCPIPartnerLines.PartyOf(Connection)?.Id ?? TheUnnamedCPO()) is { } party
                   ? EMSP.OCPITransports.MayUseLines(party)
                   : EMSP.OCPITransports.Default != OCPITransport.HTTPS;

        /// <summary>
        /// Whether a CPO may be called over HTTPS with its token.
        /// </summary>
        private Boolean MayUseHTTPS(RemoteParty_Id Partner)
            => Partner.AsPartyId() is not { } party ||
               EMSP.OCPITransports.MayUseHTTPS(party);

        /// <summary>
        /// The HTTP client to a CPO. Null, where it handed out no token and no
        /// versions URL, or where OCPI is not to be spoken to it over HTTPS.
        /// </summary>
        private V.EMSP.HTTP.EMSP2CPO_HTTPClient? HTTPClientTo(RemoteParty_Id Partner)
            => MayUseHTTPS(Partner)
                   ? emspAPI.GetCPOClient(Partner)
                   : null;

        private String NoWayTo(RemoteParty_Id Partner)

            => $"There is no way to '{Partner}' on OCPI {Label}: " +
               (Partner.AsPartyId() is { } party ? EMSP.OCPITransports.For(party) : OCPITransport.Auto) switch {
                   OCPITransport.HTTPS           => "it is to be called over HTTPS alone, and has handed out no token and no versions URL.",
                   OCPITransport.WebSocketOrSSH  => "it is to be reached over a WebSocket or SSH alone, and is not connected so.",
                   _                             => "it is not connected over a line, and has handed out no token and no versions URL."
               };


        public override Boolean TryGetCommandResult(String                             CommandId,
                                                    [NotNullWhen(true)] out JObject?   Result)
        {

            Result = commonAPI.CommandValueStore.TryGetValue(Command_Id.Parse(CommandId), out var values) && values.Result is { } result
                         ? result.ToJSON()
                         : null;

            return Result is not null;

        }

        #endregion

        #region (override) AnswerOverTheLine(Messaging)

        /// <summary>
        /// What comes over the line, taken as what comes over HTTP: the
        /// locations, sessions, charge detail records and tariffs of CPOs, and
        /// what changed at them, kept as those of HTTP are; real-time
        /// authorizations - the message AuthorizeToken -, answered by the tokens
        /// of this EMSP, and these tokens themselves; and how the commands of this
        /// EMSP went - CommandResult -, kept with the commands.
        /// </summary>
        /// <param name="Messaging">OCPI as messages over the lines of this EMSP.</param>
        public override void AnswerOverTheLine(OCPIMessaging Messaging)

            => emspAPI.AnswerOverTheLine(Messaging);

        #endregion

        #region Modules

        protected override IEnumerable<String> Modules
            => [ "locations", "tariffs", "sessions", "cdrs", "tokens", "commands" ];

        #endregion

    }

}
