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

using Newtonsoft.Json.Linq;

using org.GraphDefined.Vanaheimr.Illias;
using org.GraphDefined.Vanaheimr.Hermod.HTTP;

using cloud.charging.open.protocols.OCPI;

using cloud.charging.open.EMSP.Configuration;
using cloud.charging.open.EMSP.OCPI;

using cloud.charging.open.protocols.WWCP.Node;
using cloud.charging.open.protocols.WWCP.Node.Logging;
using cloud.charging.open.protocols.OCPI.Node;

#endregion

namespace cloud.charging.open.EMSP
{

    /// <summary>
    /// The OCPI side of this EMSP: the endpoints the roaming partners call,
    /// the partners themselves, the tokens of its customers, and what the
    /// partners pushed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Where the endpoints are.</b> The OCPI library attaches to Hermod's
    /// HTTPExt API rather than to the HTTP server, and it builds the URLs it
    /// advertises - in the versions list and in the version details - from
    /// the Host header and its own path prefix, as if that HTTPExt API sat at
    /// the root of the server. Here it sits at "/ext". So the OCPI endpoints
    /// are registered directly below the HTTPExt API ("/ext/versions",
    /// "/ext/v2.2.1/credentials", "/ext/v2.2.1/emsp/locations"), and the
    /// HTTPExt API's own root path is handed to the library as the prefix it
    /// puts into the URLs it advertises. Both then agree, which is what a
    /// partner that follows the versions list needs.
    /// </para>
    /// <para>
    /// <b>What is per version.</b> The library keeps roaming partners, tokens
    /// and the objects partners push per OCPI version, because the data
    /// structures differ between them. The web interface wants one list of
    /// each, so every version answers the same questions behind
    /// <see cref="OCPIVersion"/> and the answers are put side by side here.
    /// A partner is on exactly one version: the one it was added under, which
    /// is the one it registers on.
    /// </para>
    /// <para>
    /// <b>What is written down.</b> The library keeps its partners and its
    /// assets in append-only files of its own, below an "ocpi" directory
    /// beside the configuration file - one set per version - and reads them
    /// back when it is built. Nothing about OCPI is therefore in
    /// configuration.json but who this EMSP is and which versions it offers.
    /// </para>
    /// </remarks>
    public partial class EMSP
    {

        #region Data

        /// <summary>
        /// The directory the OCPI library keeps its files in, below the
        /// directory of the configuration file.
        /// </summary>
        public const String  OCPIDirectoryName  = "ocpi";

        private CommonHTTPAPI            ocpiAPI       = default!;
        private OCPIConfiguration        ocpiSettings  = new ();

        private readonly List<OCPIVersion>  ocpiVersions  = [];

        #endregion

        #region Properties

        /// <summary>
        /// Who this EMSP is in OCPI, and which versions it offers - as it was
        /// read at the start. Not changeable while running: see
        /// <see cref="OCPIConfiguration"/> for why an identity is a different
        /// kind of setting from an address.
        /// </summary>
        public OCPIConfiguration            OCPI
            => ocpiSettings;

        /// <summary>
        /// The library's Common HTTP API: the versions list every partner
        /// starts from.
        /// </summary>
        public CommonHTTPAPI                OCPIAPI
            => ocpiAPI;

        /// <summary>
        /// The OCPI versions this EMSP speaks, oldest first.
        /// </summary>
        public IReadOnlyList<OCPIVersion>   OCPIVersions
            => ocpiVersions;

        /// <summary>
        /// The country code and party identification of this EMSP.
        /// </summary>
        public Party_Idv3                   PartyId          { get; private set; }

        /// <summary>
        /// The same, written the way an EMSP's is written: "DE-GDF".
        /// </summary>
        /// <remarks>
        /// <see cref="Party_Idv3"/> writes itself without a separator, and
        /// with one only when told which role it is for - a CPO's is written
        /// with an asterisk, an EMSP's with a hyphen. Everything this EMSP
        /// shows about itself uses this form.
        /// </remarks>
        public String                       PartyIdText
            => PartyId.ToString(Role.EMSP);

        /// <summary>
        /// The business details of this EMSP, as its partners see them in the
        /// credentials.
        /// </summary>
        public BusinessDetails              BusinessDetails  { get; private set; } = default!;

        /// <summary>
        /// Where the OCPI endpoints of this EMSP are, from outside: the HTTPExt
        /// API's root on the external address.
        /// </summary>
        public URL                          OCPIBaseURL      { get; private set; }

        /// <summary>
        /// The versions endpoint: the one URL a roaming partner is given.
        /// </summary>
        public URL                          OCPIVersionsURL  { get; private set; }

        /// <summary>
        /// The directory the OCPI library keeps its files in.
        /// </summary>
        public String                       OCPIDirectory    { get; private set; } = default!;

        /// <summary>
        /// How many roaming partners there are, over every version.
        /// </summary>
        public Int32                        RemotePartyCount
            => ocpiVersions.Sum(version => version.RemoteParties.Count());

        /// <summary>
        /// How many tokens this EMSP has issued, over every version.
        /// </summary>
        public Int32                        TokenCount
            => ocpiVersions.Sum(version => version.Tokens.Count());

        #endregion


        #region OCPITransports

        /// <summary>
        /// Which way OCPI is spoken to the roaming partners: over HTTPS with a
        /// token, or over a WebSocket or SSH.
        /// </summary>
        public OCPITransports  OCPITransports
            => ocpiSettings.Transports ?? OCPITransports.Automatic;

        #endregion

        #region (private) BuildOCPI(Configuration)

        /// <summary>
        /// The Common HTTP API and one binding per version offered. Nothing
        /// listens here: the endpoints are on the HTTP server everything else
        /// is on, and it is started by <see cref="Start"/>.
        /// </summary>
        private void BuildOCPI(OCPIConfiguration? Configuration)
        {

            ocpiSettings     = Configuration ?? new OCPIConfiguration();

            #region Who this EMSP is

            PartyId          = Party_Idv3.From(
                                   CountryCode.Parse(ocpiSettings.CountryCode ?? OCPIConfiguration.DefaultCountryCode),
                                   Party_Id.   Parse(ocpiSettings.PartyId     ?? OCPIConfiguration.DefaultPartyId)
                               );

            BusinessDetails  = new BusinessDetails(
                                   ocpiSettings.Name ?? OCPIConfiguration.DefaultName,
                                   ocpiSettings.Website is { } website && URL.TryParse(website, out var websiteURL)
                                       ? websiteURL
                                       : null
                               );

            #endregion

            #region Where its partners find it

            // The external URL when the operator wrote one down - an EMSP
            // behind a reverse proxy is reached by a name this process has
            // never heard of - and the address this EMSP listens on otherwise.
            var external     = ocpiSettings.ExternalURL
                                   ?? WebInterfaceURL.ToString().TrimEnd('/')[..^BasePathText.Length];

            var extRoot      = ExtAPI.RootPath.ToString().TrimEnd('/');

            OCPIBaseURL      = URL.Parse($"{external}{extRoot}");
            OCPIVersionsURL  = URL.Parse($"{external}{extRoot}/versions");

            // Host and port, which is what the library puts in front of the
            // paths it advertises in the versions list.
            var externalDNSName = new Uri(external).Authority;

            #endregion

            #region Where the library writes

            OCPIDirectory    = Path.Combine(Path.GetDirectoryName(ConfigFile.Path) ?? ".", OCPIDirectoryName);

            // The partners and the tokens exchanged with them, which let
            // whoever reads them call the partners as this EMSP and this EMSP
            // as the partners: its owner's alone, before the library writes
            // the first of them.
            OwnerOnly.Directory(OCPIDirectory, problem => Log.Warning(problem, "ocpi", "security"));

            #endregion

            #region The Common HTTP API, and the versions on it

            ocpiAPI = new CommonHTTPAPI(

                          HTTPAPI:                   ExtAPI,
                          OurBaseURL:                OCPIBaseURL,
                          OurVersionsURL:            OCPIVersionsURL,

                          Description:               I18NString.Create("The OCPI endpoints of this EMSP"),

                          // At the HTTPExt API's own root, so that the paths
                          // the library serves and the paths it advertises
                          // are the same thing - see the class remarks.
                          RootPath:                  null,
                          AdditionalURLPathPrefix:   ExtAPI.RootPath,

                          ExternalDNSName:           externalDNSName,
                          HTTPServerName:            $"OpenChargingCloud EMSP v{Version}",
                          HTTPServiceName:           $"OpenChargingCloud EMSP v{Version}",

                          // What a CPO pushed into this EMSP is the CPO's,
                          // and whether it may be handed on to anybody who
                          // asks is the operator's decision, not a default.
                          LocationsAsOpenData:       ocpiSettings.LocationsAsOpenData ?? false,
                          TariffsAsOpenData:         ocpiSettings.TariffsAsOpenData   ?? false,
                          AllowDowngrades:           ocpiSettings.AllowDowngrades     ?? false,

                          // The library's own HTTP logging writes files
                          // nobody reads; what happens here goes to the event
                          // log instead. Its databases are unaffected - they
                          // are not logging, whatever the parameter is called.
                          DisableLogging:            true,
                          LoggingPath:               OCPIDirectory

                      );

            // A line the OCPI library could not write into its files is a
            // change the next start will not know, and the library says so to
            // nobody but this event. Which file and why - not the line, which
            // can hold a session, a CDR or a token.
            ocpiAPI.OnDatabaseLineNotWritten += (timestamp, writer, fileName, line, exception) =>
                Log.Exception(exception, $"OCPI: a change the next start will not know, because '{fileName}' could not be written", "ocpi", "files");

            // And the other way round: a line of those files that cannot be
            // read at the start is passed over - a partner, or what one sent,
            // that this EMSP then does not know - and said to nobody but this
            // event. Here, before the versions below are made, because making
            // them is what reads the files. Which file and why - not the line,
            // which can hold a token.
            ocpiAPI.OnDatabaseLineNotRead += (timestamp, reader, fileName, line, reason) =>
                Log.Error($"OCPI: a line of '{fileName}' could not be read, and this start passes over it: {reason}", "ocpi", "files");

            // A request whose handling threw is answered OCPI 3000 and its
            // ids, nothing more: what was thrown would tell whoever asked what
            // runs here and where it was built - at the versions list without
            // a token as well. The library says it to nobody but this event.
            // Its line and who sent it, with the ids the caller can quote - not
            // its headers, whose Authorization is a token.
            ocpiAPI.OnRequestFailed += (timestamp, request, requestId, correlationId, remotePartyId, exception) => {

                Log.Exception(
                    exception,
                    $"OCPI: {request.HTTPMethod} {request.Path} from " +
                    (remotePartyId.HasValue
                         ? $"the roaming partner '{remotePartyId}'"
                         : $"somebody at {request.RemoteSocket}") +
                    $" failed (request id {requestId}, correlation id {correlationId})",
                    "ocpi", "http"
                );

                return Task.CompletedTask;

            };

            foreach (var version in ocpiSettings.EffectiveVersions)
            {

                ocpiVersions.Add(
                    version switch {
                        "2.1.1"  => new OCPIv2_1_1(this, ocpiAPI, OCPIDirectory),
                        "2.2.1"  => new OCPIv2_2_1(this, ocpiAPI, OCPIDirectory),
                        "2.3.0"  => new OCPIv2_3_0(this, ocpiAPI, OCPIDirectory),
                        _        => throw new InvalidOperationException($"'{version}' is not an OCPI version this EMSP speaks.")
                    }
                );

            }

            #endregion

            #region Somebody discovering this EMSP

            ocpiAPI.OnGetVersionsResponse += (timestamp, api, request, response, cancellationToken) => {

                if (ocpiSettings.Logging?.Requests != false)
                    Log.Info(
                        request.RemoteParty is not null
                            ? $"The roaming partner '{request.RemoteParty.Id}' asked for the OCPI versions."
                            : $"Somebody at {request.HTTPRequest.RemoteSocket} asked for the OCPI versions" +
                              (request.AccessToken.HasValue ? " with a token this EMSP does not know." : " without a token."),
                        "ocpi", "versions"
                    );

                return Task.CompletedTask;

            };

            #endregion

            Log.Info(
                $"OCPI: this EMSP is {PartyIdText} '{BusinessDetails.Name}', speaking {String.Join(", ", ocpiVersions.Select(version => version.Label))}; " +
                $"its partners find it at {OCPIVersionsURL} and its files are below '{OCPIDirectory}'.",
                "ocpi"
            );

        }

        #endregion


        #region OCPIConfigurationJSON()

        /// <summary>
        /// The OCPI side of this EMSP, as its page in the web interface reads
        /// it: who it is, where it is, and the endpoints of every version.
        /// </summary>
        public JObject OCPIConfigurationJSON()

            => new (

                   new JProperty("party",        new JObject(
                       new JProperty("countryCode",    PartyId.CountryCode.ToString()),
                       new JProperty("partyId",        PartyId.PartyId.    ToString()),
                       new JProperty("id",             PartyIdText),
                       new JProperty("role",           "EMSP"),
                       new JProperty("name",           BusinessDetails.Name),
                       new JProperty("website",        BusinessDetails.Website?.ToString())
                   )),

                   new JProperty("endpoints",    new JObject(
                       new JProperty("base",           OCPIBaseURL.    ToString()),
                       new JProperty("versions",       OCPIVersionsURL.ToString()),
                       new JProperty("externalURL",    ocpiSettings.ExternalURL),
                       new JProperty("byVersion",      new JArray(ocpiVersions.Select(version => version.EndpointsJSON())))
                   )),

                   new JProperty("versions",     new JArray(ocpiVersions.Select(version => version.Label))),
                   new JProperty("knownVersions", new JArray(OCPIConfiguration.KnownVersions)),

                   new JProperty("settings",     new JObject(
                       new JProperty("locationsAsOpenData",  ocpiAPI.LocationsAsOpenData),
                       new JProperty("tariffsAsOpenData",    ocpiAPI.TariffsAsOpenData),
                       new JProperty("allowDowngrades",      ocpiAPI.AllowDowngrades ?? false),
                       new JProperty("transports",           OCPITransports.ToJSON()),
                       new JProperty("logRequests",          ocpiSettings.Logging?.Requests != false),
                       new JProperty("logPayloads",          ocpiSettings.Logging?.Payloads == true)
                   )),

                   new JProperty("counts",       new JObject(
                       new JProperty("partners",   RemotePartyCount),
                       new JProperty("tokens",     TokenCount),
                       new JProperty("locations",  ocpiVersions.Sum(version => version.Locations.Count())),
                       new JProperty("tariffs",    ocpiVersions.Sum(version => version.Tariffs.  Count())),
                       new JProperty("sessions",   ocpiVersions.Sum(version => version.Sessions. Count())),
                       new JProperty("cdrs",       ocpiVersions.Sum(version => version.CDRs.     Count()))
                   )),

                   new JProperty("directory",    OCPIDirectory),
                   new JProperty("file",         ConfigFile.Path)

               );

        #endregion

        #region TryGetOCPIVersion(Label, out Version)

        /// <summary>
        /// The version written as "2.2.1", or false when this EMSP does not
        /// offer it.
        /// </summary>
        public Boolean TryGetOCPIVersion(String?                                 Label,
                                         [NotNullWhen(true)] out OCPIVersion?    Version)
        {

            Version = ocpiVersions.FirstOrDefault(version => String.Equals(version.Label, Label?.Trim(), StringComparison.OrdinalIgnoreCase));

            return Version is not null;

        }

        #endregion


        #region Roaming partners

        #region RemotePartiesJSON(IncludeSecrets)

        /// <summary>
        /// Every roaming partner, over every version, as the Roaming partners
        /// page reads them.
        /// </summary>
        /// <param name="IncludeSecrets">Whether the access tokens travel along; only to whoever may manage partners.</param>
        public JObject RemotePartiesJSON(Boolean IncludeSecrets)

            => new (
                   new JProperty("partners",   new JArray(
                       ocpiVersions.SelectMany(version => version.RemoteParties).
                                    OrderBy   (party   => party.Id.ToString()).
                                    Select    (party   => party.ToJSON(IncludeSecrets))
                   )),
                   new JProperty("versions",   new JArray(ocpiVersions.Select(version => version.Label))),
                   new JProperty("roles",      new JArray("CPO", "EMSP", "HUB", "NSP", "SCSP", "OTHER")),
                   new JProperty("ourVersionsURL", OCPIVersionsURL.ToString())
               );

        #endregion

        #region AddRemotePartyAsync(JSON)

        /// <summary>
        /// Add a roaming partner, on the version the request names.
        /// </summary>
        /// <remarks>
        /// An empty token of ours means "make one up", and the made-up one
        /// comes back in the result - it is what the operator hands to the
        /// partner, so it has to be shown once. The library keeps it readable,
        /// because it has to compare it on every request; the page shows it
        /// only to whoever may manage partners.
        /// </remarks>
        public async Task<OCPIOperationResult> AddRemotePartyAsync(JObject JSON)
        {

            #region The version

            var label = JSON.Value<String>("version")?.Trim();

            if (String.IsNullOrEmpty(label))
                label = ocpiVersions.LastOrDefault()?.Label;

            if (!TryGetOCPIVersion(label, out var version))
                return OCPIOperationResult.Failed($"'{label}' is not an OCPI version this EMSP offers; there are {String.Join(", ", ocpiVersions.Select(v => v.Label))}.");

            #endregion

            #region Who they are

            if (!CountryCode.TryParse(JSON.Value<String>("countryCode")?.Trim().ToUpperInvariant() ?? "", out var countryCode))
                return OCPIOperationResult.Failed("A 'countryCode' of two letters is required, e.g. \"DE\".");

            if (!Party_Id.TryParse(JSON.Value<String>("partyId")?.Trim().ToUpperInvariant() ?? "", out var partyId))
                return OCPIOperationResult.Failed("A 'partyId' of three letters or digits is required, e.g. \"GEF\".");

            var roleText = JSON.Value<String>("role")?.Trim();

            if (String.IsNullOrEmpty(roleText))
                roleText = "CPO";

            if (!Role.TryParse(roleText.ToUpperInvariant(), out var role))
                return OCPIOperationResult.Failed($"'{roleText}' is not an OCPI role; there are CPO, EMSP, HUB, NSP, SCSP and OTHER.");

            if (countryCode == PartyId.CountryCode && partyId == PartyId.PartyId && role == Role.EMSP)
                return OCPIOperationResult.Failed("That is this EMSP itself; an EMSP cannot be its own roaming partner.");

            var name = JSON.Value<String>("name")?.Trim();

            if (String.IsNullOrEmpty(name))
                return OCPIOperationResult.Failed("A 'name' is required: what the partner calls itself.");

            URL? website = null;

            if (JSON.Value<String>("website")?.Trim() is { Length: > 0 } websiteText)
            {

                if (!URL.TryParse(websiteText, out var websiteURL))
                    return OCPIOperationResult.Failed($"'{websiteText}' is not a URL.");

                website = websiteURL;

            }

            #endregion

            #region The tokens, and where to send ours

            AccessToken ourToken;

            if (JSON.Value<String>("ourToken")?.Trim() is { Length: > 0 } ourTokenText)
            {

                if (!AccessToken.TryParse(ourTokenText, out ourToken))
                    return OCPIOperationResult.Failed("'ourToken' is not a token the OCPI library accepts.");

            }
            else
                ourToken = AccessToken.NewRandom();

            AccessToken?  theirToken        = null;
            URL?          theirVersionsURL  = null;

            var theirTokenText = JSON.Value<String>("theirToken")?.  Trim();
            var theirURLText   = JSON.Value<String>("versionsURL")?. Trim();

            if (!String.IsNullOrEmpty(theirTokenText) || !String.IsNullOrEmpty(theirURLText))
            {

                if (String.IsNullOrEmpty(theirTokenText) || String.IsNullOrEmpty(theirURLText))
                    return OCPIOperationResult.Failed("To start the peering from here both are needed: the partner's token ('theirToken') and its versions URL ('versionsURL'). Leave both empty to let the partner come to this EMSP.");

                if (!AccessToken.TryParse(theirTokenText, out var parsedTheirToken))
                    return OCPIOperationResult.Failed("'theirToken' is not a token the OCPI library accepts.");

                if (!URL.TryParse(theirURLText, out var parsedURL))
                    return OCPIOperationResult.Failed($"'{theirURLText}' is not a URL.");

                theirToken        = parsedTheirToken;
                theirVersionsURL  = parsedURL;

            }

            #endregion

            var spec = new RemotePartySpec(countryCode, partyId, role, name, website, ourToken, theirToken, theirVersionsURL);

            #region Not twice

            foreach (var other in ocpiVersions)
            {
                if (other.GetRemoteParty(spec.Id) is not null)
                    return OCPIOperationResult.Failed($"There already is a roaming partner '{spec.Id}' on OCPI {other.Label}. Remove it first to add it again.");
            }

            #endregion

            var addition = await version.AddRemoteParty(spec);

            if (!addition.Success)
                return addition.NotSaved
                           ? OCPIOperationResult.Failed($"The roaming partner '{spec.Id}' was not added: {addition.Message}", NotSaved: true)
                           : OCPIOperationResult.Failed(addition.Message);

            Log.Notice(
                $"The roaming partner '{spec.Id}' ('{name}') was added on OCPI {version.Label}" +
                (spec.CanRegister
                     ? $", with its token and its versions URL {theirVersionsURL}: this EMSP can start the peering."
                     : ": it is expected to register with the token it was given."),
                "ocpi", "partner"
            );

            var added = version.GetRemoteParty(spec.Id);

            return OCPIOperationResult.Ok(
                       $"The roaming partner '{spec.Id}' was added on OCPI {version.Label}.",
                       new JObject(
                           new JProperty("id",        spec.Id.ToString()),
                           new JProperty("version",   version.Label),
                           new JProperty("ourToken",  ourToken.ToString()),
                           new JProperty("partner",   added?.ToJSON(IncludeSecrets: true))
                       )
                   );

        }

        #endregion

        #region RegisterRemotePartyAsync(Label, Id)

        /// <summary>
        /// Start the peering with a partner: fetch their versions with the
        /// token they handed out, and POST this EMSP's credentials to them.
        /// </summary>
        public async Task<OCPIOperationResult> RegisterRemotePartyAsync(String? Label, String? Id)
        {

            if (!TryGetOCPIVersion(Label, out var version))
                return OCPIOperationResult.Failed($"'{Label}' is not an OCPI version this EMSP offers.");

            if (!RemoteParty_Id.TryParse(Id, out var remotePartyId))
                return OCPIOperationResult.Failed($"'{Id}' is not a remote party identification; they look like \"DE-GEF_CPO\".");

            Log.Info($"Starting the OCPI {version.Label} peering with '{remotePartyId}' ...", "ocpi", "credentials", "partner");

            var result = await version.Register(remotePartyId);

            Log.Log(
                result.Success ? LogLevel.Notice : LogLevel.Warning,
                result.Message,
                "ocpi", "credentials", "partner"
            );

            return result;

        }

        #endregion

        #region RemoveRemotePartyAsync(Label, Id)

        /// <summary>
        /// Forget a roaming partner. Its token stops opening this EMSP the
        /// moment this returns; what it pushed stays, because that is a record
        /// and not a setting.
        /// </summary>
        public async Task<OCPIOperationResult> RemoveRemotePartyAsync(String? Label, String? Id)
        {

            if (!TryGetOCPIVersion(Label, out var version))
                return OCPIOperationResult.Failed($"'{Label}' is not an OCPI version this EMSP offers.");

            if (!RemoteParty_Id.TryParse(Id, out var remotePartyId))
                return OCPIOperationResult.Failed($"'{Id}' is not a remote party identification.");

            if (version.GetRemoteParty(remotePartyId) is not RemotePartySummary party)
                return OCPIOperationResult.Failed($"There is no roaming partner '{remotePartyId}' on OCPI {version.Label}.");

            var removed = await version.RemoveRemoteParty(remotePartyId);

            if (!removed.Success)
                return removed.NotSaved
                           ? OCPIOperationResult.Failed($"The roaming partner '{remotePartyId}' was not removed, and its token still opens this EMSP: {removed.Message}", NotSaved: true)
                           : OCPIOperationResult.Failed($"The roaming partner '{remotePartyId}' could not be removed.");

            Log.Notice($"The roaming partner '{remotePartyId}' was removed from OCPI {version.Label}; its token no longer opens this EMSP.", "ocpi", "partner");

            // The roots of a CPO this EMSP no longer peers with go with it:
            // see EMSP.OperatorRoots.cs.
            var roots = ForgetRootsOfAPartnerGone(party);

            return OCPIOperationResult.Ok($"The roaming partner '{remotePartyId}' was removed.{(roots is null ? "" : " " + roots)}");

        }

        #endregion

        #endregion

        #region Tokens

        #region TokensJSON()

        /// <summary>
        /// Every token this EMSP issued, over every version, as the Tokens
        /// page reads them.
        /// </summary>
        public JObject TokensJSON()

            => new (
                   new JProperty("tokens",     new JArray(ocpiVersions.SelectMany(version => version.Tokens))),
                   new JProperty("versions",   new JArray(ocpiVersions.Select(version => version.Label))),
                   new JProperty("types",      new JArray("RFID", "APP_USER", "AD_HOC_USER", "OTHER")),
                   new JProperty("whitelists", new JArray("ALWAYS", "ALLOWED", "ALLOWED_OFFLINE", "NEVER")),
                   new JProperty("issuer",     BusinessDetails.Name),
                   new JProperty("partyId",    PartyIdText)
               );

        #endregion

        #region AddTokenAsync(JSON)

        /// <summary>
        /// Issue a token to a customer, on the version the request names.
        /// </summary>
        public async Task<OCPIOperationResult> AddTokenAsync(JObject JSON)
        {

            var label = JSON.Value<String>("version")?.Trim();

            if (String.IsNullOrEmpty(label))
                label = ocpiVersions.LastOrDefault()?.Label;

            if (!TryGetOCPIVersion(label, out var version))
                return OCPIOperationResult.Failed($"'{label}' is not an OCPI version this EMSP offers.");

            if (!Token_Id.TryParse(JSON.Value<String>("uid")?.Trim() ?? "", out var tokenId))
                return OCPIOperationResult.Failed("A 'uid' is required: what the card or the app sends.");

            if (version.HasToken(tokenId))
                return OCPIOperationResult.Failed($"There already is a token '{tokenId}' on OCPI {version.Label}. Remove it first to issue it again.");

            var typeText = JSON.Value<String>("type")?.Trim().ToUpperInvariant();

            if (String.IsNullOrEmpty(typeText))
                typeText = "RFID";

            if (!TokenType.TryParse(typeText, out var tokenType))
                return OCPIOperationResult.Failed($"'{typeText}' is not a token type; there are RFID, APP_USER, AD_HOC_USER and OTHER.");

            var contractId = JSON.Value<String>("contractId")?.Trim();

            if (String.IsNullOrEmpty(contractId))
                contractId = $"{PartyId.CountryCode}-{PartyId.PartyId}-C{tokenId}";

            var whitelistText = JSON.Value<String>("whitelist")?.Trim().ToUpperInvariant();

            if (String.IsNullOrEmpty(whitelistText))
                whitelistText = "ALLOWED";

            if (!WhitelistType.TryParse(whitelistText, out var whitelist))
                return OCPIOperationResult.Failed($"'{whitelistText}' is not a whitelist type; there are ALWAYS, ALLOWED, ALLOWED_OFFLINE and NEVER.");

            Languages? language = null;

            if (JSON.Value<String>("language")?.Trim() is { Length: > 0 } languageText)
            {

                if (!Enum.TryParse<Languages>(languageText, true, out var parsedLanguage))
                    return OCPIOperationResult.Failed($"'{languageText}' is not a language this EMSP knows; use a two-letter code such as \"de\" or \"en\".");

                language = parsedLanguage;

            }

            var spec = new TokenSpec(
                           tokenId,
                           tokenType,
                           contractId,
                           JSON.Value<String>("issuer")?.Trim() is { Length: > 0 } issuer ? issuer : BusinessDetails.Name,
                           JSON.Value<Boolean?>("valid") ?? true,
                           whitelist,
                           JSON.Value<String>("visualNumber")?.Trim() is { Length: > 0 } visual ? visual : null,
                           language
                       );

            var error = await version.AddToken(spec);

            if (error is not null)
                return OCPIOperationResult.Failed(error);

            Log.Notice($"The token '{tokenId}' ({tokenType}, contract {contractId}) was issued on OCPI {version.Label}.", "ocpi", "tokens");

            return OCPIOperationResult.Ok(
                       $"The token '{tokenId}' was issued on OCPI {version.Label}.",
                       new JObject(
                           new JProperty("uid",      tokenId.ToString()),
                           new JProperty("version",  version.Label)
                       )
                   );

        }

        #endregion

        #region RemoveTokenAsync(Label, Id)

        /// <summary>
        /// Take a token away from a customer.
        /// </summary>
        public async Task<OCPIOperationResult> RemoveTokenAsync(String? Label, String? Id)
        {

            if (!TryGetOCPIVersion(Label, out var version))
                return OCPIOperationResult.Failed($"'{Label}' is not an OCPI version this EMSP offers.");

            if (!Token_Id.TryParse(Id ?? "", out var tokenId))
                return OCPIOperationResult.Failed($"'{Id}' is not a token identification.");

            if (!version.HasToken(tokenId))
                return OCPIOperationResult.Failed($"There is no token '{tokenId}' on OCPI {version.Label}.");

            if (!await version.RemoveToken(tokenId))
                return OCPIOperationResult.Failed($"The token '{tokenId}' could not be removed.");

            Log.Notice($"The token '{tokenId}' was taken away on OCPI {version.Label}.", "ocpi", "tokens");

            return OCPIOperationResult.Ok($"The token '{tokenId}' was removed.");

        }

        #endregion

        #endregion

        #region What the partners sent

        /// <summary>
        /// Everything the partners pushed of one kind, over every version.
        /// </summary>
        public JObject RoamingDataJSON(String Kind)
        {

            var items = Kind switch {
                            "locations"  => ocpiVersions.SelectMany(version => version.Locations),
                            "tariffs"    => ocpiVersions.SelectMany(version => version.Tariffs),
                            "sessions"   => ocpiVersions.SelectMany(version => version.Sessions),
                            "cdrs"       => ocpiVersions.SelectMany(version => version.CDRs),
                            _            => throw new ArgumentException($"'{Kind}' is not something a roaming partner sends.", nameof(Kind))
                        };

            return new JObject(
                       new JProperty("kind",      Kind),
                       new JProperty("versions",  new JArray(ocpiVersions.Select(version => version.Label))),
                       new JProperty("items",     new JArray(items))
                   );

        }

        #endregion

    }

}
