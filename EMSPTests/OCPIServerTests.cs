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

using NUnit.Framework;

using org.GraphDefined.Vanaheimr.Illias;
using org.GraphDefined.Vanaheimr.Hermod;
using org.GraphDefined.Vanaheimr.Hermod.HTTP;
using org.GraphDefined.Vanaheimr.Hermod.WebSocket;

using cloud.charging.open.EMSP.Configuration;

using cloud.charging.open.protocols.WWCP.Node.Logins;
using cloud.charging.open.protocols.WWCP.Node.Configuration;
using cloud.charging.open.protocols.WWCP.Node.TestKit;
using cloud.charging.open.protocols.WWCP.Node.Connections;

using cloud.charging.open.protocols.OCPI.Transport;
using cloud.charging.open.protocols.WWCP.WebSockets;
using cloud.charging.open.protocols.WWCP.NetworkingNode;

#endregion

namespace cloud.charging.open.EMSP.Tests
{

    /// <summary>
    /// The WebSocket server of OCPI of an EMSP: its section of the file, and a
    /// CPO that connects to it - let in where it is written down as a
    /// connection the other end makes, and not otherwise.
    /// </summary>
    public class OCPIServerTests
    {

        #region Data

        private String  directory  = default!;
        private EMSP?   emsp;

        #endregion

        #region SetUp / TearDown

        [SetUp]
        public void MakeADirectory()
        {
            directory = TestEMSPs.TemporaryDirectory("ocpi-server");
        }

        [TearDown]
        public async Task StopAndRemove()
        {

            if (emsp is not null)
                await emsp.DisposeAsync();

            emsp = null;

            TestEMSPs.Remove(directory);

        }

        #endregion


        #region TheSection_IsOffAndAtItsOwnPort_WhereItSaysNothing()

        /// <summary>
        /// Where the file says nothing, the server is off, at a port of its own
        /// beside the web interface's, and lets a client authenticate in every way.
        /// </summary>
        [Test]
        public void TheSection_IsOffAndAtItsOwnPort_WhereItSaysNothing()
        {

            var effective = new MessageServerConfiguration().Effective(EMSP.DefaultWebSocketPort);

            Assert.Multiple(() => {
                Assert.That(effective.IsEnabled,             Is.False);
                Assert.That(effective.TakesSSH,              Is.False);
                Assert.That(effective.TCPPort,               Is.EqualTo(IPPort.Parse(2359)));
                Assert.That(effective.TCPPort,               Is.Not.EqualTo(EMSP.DefaultHTTPPort));
                Assert.That(effective.ClientAuthentication,  Is.EqualTo(WebSocketClientAuthentications.All));
            });

        }

        #endregion

        #region TheSection_ComesBackAsItWasWritten()

        /// <summary>
        /// The section, read from the file and written again, is what was written.
        /// </summary>
        [Test]
        public void TheSection_ComesBackAsItWasWritten()
        {

            var written = new JObject(
                              new JProperty("webSocketServer", new JObject(
                                  new JProperty("enabled",               true),
                                  new JProperty("address",               "127.0.0.1"),
                                  new JProperty("port",                  4711),
                                  new JProperty("clientAuthentication",  new JArray("httpAuthOverTLS", "tlsClientCertificate")),
                                  new JProperty("ssh",                   new JObject(new JProperty("enabled", true)))
                              ))
                          );

            Assert.That(EMSPConfiguration.TryParse(written, out var configuration, out var error), Is.True, error);

            var section = configuration!.OCPIServer!;

            Assert.Multiple(() => {
                Assert.That(section.IsEnabled,              Is.True);
                Assert.That(section.TakesSSH,               Is.True);
                Assert.That(section.TCPPort,                Is.EqualTo(IPPort.Parse(4711)));
                Assert.That(section.Address?.ToString(),    Is.EqualTo("127.0.0.1"));
                Assert.That(section.ClientAuthentication,   Is.EqualTo(new[] { WebSocketClientAuthentication.HTTPAuthOverTLS, WebSocketClientAuthentication.TLSClientCertificate }));
                Assert.That(configuration.ToJSON().ToString(), Is.EqualTo(written.ToString()));
            });

        }

        #endregion

        #region TheSection_IsRefused_WhereItIsWrong(Section)

        /// <summary>
        /// A section that is wrong is refused, and says what is wrong with it.
        /// </summary>
        [TestCase("""{ "webSocketServer": "on" }""",                                   "must be a JSON object")]
        [TestCase("""{ "webSocketServer": { "clientAuthentication": [ "ssh" ] } }""",  "no way a client may authenticate")]
        [TestCase("""{ "webSocketServer": { "clientAuthentication": [ ] } }""",        "at least one way")]
        [TestCase("""{ "webSocketServer": { "address": "here" } }""",                  "must be an IP address")]
        [TestCase("""{ "webSocketServer": { "ssh": true } }""",                        "must be a JSON object")]
        public void TheSection_IsRefused_WhereItIsWrong(String  Section,
                                                        String  Says)
        {

            Assert.That(EMSPConfiguration.TryParse(JObject.Parse(Section), out _, out var error), Is.False);
            Assert.That(error, Does.Contain(Says));

        }

        #endregion


        #region (private) StartAnEMSPThatLetsCPOsIn()

        /// <summary>
        /// An EMSP of OCPI 2.2.1 whose WebSocket server of OCPI listens on
        /// 127.0.0.1, at a port of its own, letting a client in by HTTP
        /// authentication without TLS. Where one of its ports was taken before
        /// it could bind it, it is made again on fresh ports.
        /// </summary>
        private async Task<EMSP> StartAnEMSPThatLetsCPOsIn()
        {

            emsp = await TestPorts.StartedOnFreshPorts(() => {

                var configuration = TestEMSPs.Offline;

                configuration.Add(new JProperty("ocpi", new JObject(
                                      new JProperty("countryCode",  "DE"),
                                      new JProperty("partyId",      "GDF"),
                                      new JProperty("versions",     new JArray("2.2.1"))
                                  )));

                configuration.Add(new JProperty("webSocketServer", new JObject(
                                      new JProperty("enabled",               true),
                                      new JProperty("address",               "127.0.0.1"),
                                      new JProperty("port",                  TestPorts.Free().ToUInt16()),
                                      new JProperty("clientAuthentication",  new JArray("httpAuthWithoutTLS"))
                                  )));

                return TestEMSPs.New(directory, configuration);

            });

            Assert.That(emsp.OCPIServer.Running, Is.True, "The WebSocket server of OCPI is switched on in the file, and not running.");

            return emsp;

        }

        #endregion

        #region (private static) ConnectAs(EMSP, Login, Password, Subprotocol)

        /// <summary>
        /// Connect to the WebSocket port of OCPI of the given EMSP under the given
        /// login, offering the given subprotocol: the answer to the handshake.
        /// </summary>
        private static async Task<(WebSocketClient Client, HTTPResponse Response)> ConnectAs(EMSP    EMSP,
                                                                                             String  Login,
                                                                                             String  Password,
                                                                                             String  Subprotocol)
        {

            var client = new WebSocketClient(
                             URL.Parse($"ws://127.0.0.1:{EMSP.OCPIServer.Settings.TCPPort}/{Login}"),
                             HTTPAuthentication:     HTTPBasicAuthentication.Create(Login, Password),
                             SecWebSocketProtocols:  [ Subprotocol ]
                         );

            var (_, response) = await client.Connect(MaxNumberOfRetries: 0);

            return (client, response);

        }

        #endregion


        #region ACPO_ThatIsWrittenDown_IsLetIn_OverTheSubprotocolOfItsVersion()

        /// <summary>
        /// A CPO written down as one that connects, with a password of its
        /// WebSocket login, connects over the subprotocol of its version of OCPI,
        /// and the EMSP sees the connection as up.
        /// </summary>
        [Test]
        public async Task ACPO_ThatIsWrittenDown_IsLetIn_OverTheSubprotocolOfItsVersion()
        {

            var emsp     = await StartAnEMSPThatLetsCPOsIn();
            var password = RandomExtensions.RandomString(32);

            Assert.That(emsp.OCPIServer.Logins.TrySetPasswordAuthentication(User_Id.Parse("cpo01"), password, null, I18NString.Create("tests"), out var error),
                        Is.True, error);

            Assert.That(emsp.Connections.TryAddConnection(I18NString.Create("The CPO, connecting"),
                                                          URL.Parse($"ws://127.0.0.1:{emsp.OCPIServer.Settings.TCPPort}/cpo01"),
                                                          "CPO", true, null, null,
                                                          out var inbound, out error,
                                                          Inbound:      true,
                                                          OCPIVersion:  "2.2.1"),
                        Is.True, error);

            var (client, response) = await ConnectAs(emsp, "cpo01", password, OCPIWireNames.SubprotocolOf("2.2.1"));

            try
            {

                Assert.That(response.HTTPStatusCode, Is.EqualTo(HTTPStatusCode.SwitchingProtocols));

                var until = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(10);

                while (emsp.ConnectionStates.GetValueOrDefault(inbound!)?.Status != ConnectionStatus.Connected && DateTimeOffset.UtcNow < until)
                    await Task.Delay(25);

                Assert.Multiple(() => {
                    Assert.That(emsp.ConnectionStates[inbound!].Status,  Is.EqualTo(ConnectionStatus.Connected));
                    Assert.That(emsp.OutboundConnections[inbound!],      Does.Contain("(ocpi2.2.1)"));
                });

            }
            finally
            {
                await client.Close();
            }

        }

        #endregion

        #region ACPO_DoesNotSignIn_OverOCPP()

        /// <summary>
        /// A CPO written down as one that connects, with the right password, does
        /// not get in over a subprotocol of OCPP: the port speaks OCPI, and
        /// nothing else.
        /// </summary>
        [Test]
        public async Task ACPO_DoesNotSignIn_OverOCPP()
        {

            var emsp     = await StartAnEMSPThatLetsCPOsIn();
            var password = RandomExtensions.RandomString(32);

            Assert.That(emsp.OCPIServer.Logins.TrySetPasswordAuthentication(User_Id.Parse("cpo03"), password, null, I18NString.Create("tests"), out var error),
                        Is.True, error);

            Assert.That(emsp.Connections.TryAddConnection(I18NString.Create("The CPO, connecting"),
                                                          URL.Parse($"ws://127.0.0.1:{emsp.OCPIServer.Settings.TCPPort}/cpo03"),
                                                          "CPO", true, null, null,
                                                          out _, out error,
                                                          Inbound:      true,
                                                          OCPIVersion:  "2.2.1"),
                        Is.True, error);

            foreach (var subprotocol in new[] { "ocpp2.1", "ocpp1.6" })
            {

                var (client, response) = await ConnectAs(emsp, "cpo03", password, subprotocol);

                try
                {
                    Assert.That(response.HTTPStatusCode, Is.Not.EqualTo(HTTPStatusCode.SwitchingProtocols), $"The CPO got in over {subprotocol}.");
                }
                finally
                {
                    await client.Close();
                }

            }

        }

        #endregion

        #region ALogin_ThatIsNoCPOThatConnects_IsTurnedAway()

        /// <summary>
        /// A WebSocket login under whose name no connection is written down is
        /// turned away, however right its password is: nothing that is not
        /// written down gets in.
        /// </summary>
        [Test]
        public async Task ALogin_ThatIsNoCPOThatConnects_IsTurnedAway()
        {

            var emsp     = await StartAnEMSPThatLetsCPOsIn();
            var password = RandomExtensions.RandomString(32);

            Assert.That(emsp.OCPIServer.Logins.TrySetPasswordAuthentication(User_Id.Parse("cpo02"), password, null, I18NString.Create("tests"), out var error),
                        Is.True, error);

            var (client, response) = await ConnectAs(emsp, "cpo02", password, OCPIWireNames.SubprotocolOf("2.2.1"));

            try
            {
                Assert.That(response.HTTPStatusCode, Is.Not.EqualTo(HTTPStatusCode.SwitchingProtocols));
            }
            finally
            {
                await client.Close();
            }

        }

        #endregion

        #region ACPO_IsHeldToItsRights_InWhatItAsks_AndWhatItIsTold()

        /// <summary>
        /// What a CPO asks over its line, and what the EMSP sends it, is what the
        /// rights profile of its login allows - "full" where it says nothing, the
        /// EMSP's "readOnly" reads and changes nothing, and a profile that allows
        /// nothing refuses both ways -, from the next message on.
        /// </summary>
        [Test]
        public async Task ACPO_IsHeldToItsRights_InWhatItAsks_AndWhatItIsTold()
        {

            var emsp      = await StartAnEMSPThatLetsCPOsIn();
            var login     = User_Id.Parse("cpo01");
            var password  = RandomExtensions.RandomString(32);
            var logins    = emsp.OCPIServer.Logins;

            Assert.That(logins.TrySetPasswordAuthentication(login, password, null, I18NString.Create("tests"), out var error),
                        Is.True, error);

            Assert.That(emsp.Connections.TryAddConnection(I18NString.Create("The CPO, connecting"),
                                                          URL.Parse($"ws://127.0.0.1:{emsp.OCPIServer.Settings.TCPPort}/cpo01"),
                                                          "CPO", true, null, null,
                                                          out var inbound, out error,
                                                          Inbound:      true,
                                                          OCPIVersion:  "2.2.1"),
                        Is.True, error);

            // The EMSP answers nothing of the hubs' by itself: a handler of the
            // test's, so that what the gate does is what is seen.
            emsp.OCPINetworkingNode.Messaging.Handle("2.2.1", "GetClientInfos", (request, cancellationToken) => Task.FromResult(OCPIReply.Answer()));

            var cpo     = new OCPINetworkingNode(NetworkingNode_Id.Parse("cpo01"));
            var client  = new WWCPWebSocketClient(
                              cpo,
                              URL.Parse($"ws://127.0.0.1:{emsp.OCPIServer.Settings.TCPPort}/cpo01"),
                              HTTPAuthentication:     HTTPBasicAuthentication.Create("cpo01", password),
                              SecWebSocketProtocols:  [ OCPIWireNames.SubprotocolOf("2.2.1") ],
                              DisableWebSocketPings:  true
                          );

            var response = await cpo.ConnectWebSocketClient(client, EMSPOnTheLine);

            try
            {

                Assert.That(response.HTTPStatusCode, Is.EqualTo(HTTPStatusCode.SwitchingProtocols));

                var until = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(10);

                while (emsp.ConnectionStates.GetValueOrDefault(inbound!)?.Status != ConnectionStatus.Connected && DateTimeOffset.UtcNow < until)
                    await Task.Delay(25);

                Task<OCPIMessageResult> Ask()
                    => cpo.Messaging.SendRequest(EMSPOnTheLine, "2.2.1", "GetClientInfos", new JObject());

                Task<OCPIMessageResult> Tell()
                    => emsp.OCPINetworkingNode.Messaging.SendRequest(NetworkingNode_Id.Parse("cpo01"), "2.2.1", "PutClientInfo", new JObject());

                Assert.That(logins.GetRightsProfile(ConnectionUse.OCPI, "readOnly"), Is.Not.Null, "The EMSP's preset is not written.");

                var askedInFull  = await Ask();
                var toldInFull   = await Tell();

                Assert.Multiple(() => {
                    Assert.That(askedInFull.IsAnswer,   Is.True, askedInFull.ToString());
                    Assert.That(toldInFull. ErrorCode,  Is.Not.EqualTo(OCPIFrameErrors.SecurityError), toldInFull.ToString());
                });

                Assert.That(logins.TrySetRights(login, ConnectionUse.OCPI, "readOnly", out error, out _), Is.True, error);

                var askedReadOnly  = await Ask();
                var toldReadOnly   = await Tell();

                Assert.Multiple(() => {
                    Assert.That(askedReadOnly.IsAnswer,   Is.True, askedReadOnly.ToString());
                    Assert.That(toldReadOnly. ErrorCode,  Is.Not.EqualTo(OCPIFrameErrors.SecurityError), toldReadOnly.ToString());
                });

                Assert.That(RightsProfile.TryCreate("nothing", "Nothing", ConnectionUse.OCPI, [], [], null, out var nothing, out error), Is.True, error);
                Assert.That(logins.TryAddOrUpdateRightsProfile(nothing!, out error, out _), Is.True, error);
                Assert.That(logins.TrySetRights(login, ConnectionUse.OCPI, "nothing", out error, out _), Is.True, error);

                var refused  = await Ask();
                var keptBack = await Tell();

                Assert.Multiple(() => {
                    Assert.That(refused. ErrorCode,  Is.EqualTo(OCPIFrameErrors.SecurityError), refused.ToString());
                    Assert.That(keptBack.ErrorCode,  Is.EqualTo(OCPIFrameErrors.SecurityError), keptBack.ToString());
                    Assert.That(keptBack.ToString(), Does.Contain("hubclientinfo:edit"));
                });

            }
            finally
            {
                await client.Close();
            }

        }

        private static readonly NetworkingNode_Id EMSPOnTheLine = NetworkingNode_Id.Parse("emsp");

        #endregion

        #region ACPO_AsAPeer_IsHeldToItsRights_ReadWithTheCatalogueOfOCPI()

        /// <summary>
        /// A CPO as a peer of the EMSP - one it connects to, or one let in as an
        /// inbound connection - starts from the preset of its role, which the
        /// EMSP writes into peers.json with every right, as before; rights of
        /// its own are read with the catalogue of OCPI, as those of a login, and
        /// a variant the catalogue does not know is refused when saved.
        /// </summary>
        [Test]
        public async Task ACPO_AsAPeer_IsHeldToItsRights_ReadWithTheCatalogueOfOCPI()
        {

            var emsp = await StartAnEMSPThatLetsCPOsIn();

            Assert.That(emsp.Connections.TryAddConnection(I18NString.Create("A CPO the EMSP connects to"),
                                                          URL.Parse($"ws://127.0.0.1:{TestPorts.Free()}/cpo03"),
                                                          "CPO", true, null, null,
                                                          out var connectionId, out var error,
                                                          OCPIVersion: "2.2.1"),
                        Is.True, error);

            var peer = emsp.Connections.PeerOf(connectionId!)!;

            Assert.Multiple(() => {
                Assert.That(emsp.ConnectingOf(ConnectionUse.OCPI).Actions,                                 Is.SameAs(OCPIActionPermissions.All));
                Assert.That(emsp.Connections.GetPeerRightsProfile(ConnectionUse.OCPI, "peer.observer"),    Is.Not.Null);
                Assert.That(emsp.Connections.GetPeerRightsProfile(ConnectionUse.OCPI, "peer.service"),     Is.Not.Null);
                Assert.That(emsp.Connections.GetPeerRightsProfile(ConnectionUse.OCPI, "readOnly"),         Is.Not.Null);
                Assert.That(emsp.PeerProfileOf(peer).Id,                                                   Does.StartWith("peer."));
                Assert.That(emsp.WhyMayNotSend(peer, ConnectionUse.OCPI, "PutClientInfo",  new JObject()), Is.Null);
            });

            Assert.That(emsp.Connections.TryUpdatePeer(peer.Id, null, null, null, null,
                                                       new JObject(new JProperty("inbound",  new JArray("*:read")),
                                                                   new JProperty("outbound", new JArray("hubclientinfo:read"))),
                                                       out error),
                        Is.True, error);

            peer = emsp.Connections.PeerOf(connectionId!)!;

            Assert.Multiple(() => {
                Assert.That(emsp.WhyMayNotSend(peer, ConnectionUse.OCPI, "GetClientInfos", new JObject()), Is.Null);
                Assert.That(emsp.WhyMayNotSend(peer, ConnectionUse.OCPI, "PutClientInfo",  new JObject()), Does.Contain("hubclientinfo:edit"));
            });

            Assert.That(emsp.Connections.TryUpdatePeer(peer.Id, null, null, null, null,
                                                       new JObject(new JProperty("inbound",  new JArray("PutClientInfo:nonsense")),
                                                                   new JProperty("outbound", new JArray())),
                                                       out error),
                        Is.False, "A variant the catalogue of OCPI does not know.");

        }

        #endregion

        #region ACPO_TheEMSPConnectsTo_IsNamed_OrIsTheOnlyOne()

        /// <summary>
        /// A connection to a CPO names its party. One that names none is of the
        /// only CPO this EMSP knows - and of nobody as soon as there are two:
        /// what comes over it changes what belongs to that CPO.
        /// </summary>
        [Test]
        public async Task ACPO_TheEMSPConnectsTo_IsNamed_OrIsTheOnlyOne()
        {

            var configuration = TestEMSPs.Offline;

            configuration.Add(new JProperty("ocpi", new JObject(
                                  new JProperty("countryCode",  "DE"),
                                  new JProperty("partyId",      "GDF"),
                                  new JProperty("versions",     new JArray("2.3.0"))
                              )));

            emsp = TestEMSPs.New(directory, configuration);

            var version = emsp.OCPIVersions.Single();

            async Task Partner(String PartyId)
            {

                var added = await emsp.AddRemotePartyAsync(new JObject(
                                      new JProperty("version",      "2.3.0"),
                                      new JProperty("countryCode",  "DE"),
                                      new JProperty("partyId",      PartyId),
                                      new JProperty("role",         "CPO"),
                                      new JProperty("name",         PartyId)
                                  ));

                Assert.That(added.Success, Is.True, added.Message);

            }

            void Connection(String? Party)
                => Assert.That(emsp.Connections.TryAddConnection(I18NString.Create("A CPO the EMSP connects to"),
                                                                 URL.Parse($"ws://127.0.0.1:{TestPorts.Free()}/DE-GDF"),
                                                                 "CPO", false, null, null,
                                                                 out _, out var error,
                                                                 RemoteNodeId:  Party,
                                                                 OCPIVersion:   "2.3.0"),
                               Is.True, error);

            Assert.That(version.TheOnlyCPO,                 Is.Null,  "There is none.");

            await Partner("GEF");
            Connection(null);
            Connection("DE-GEF");

            Assert.That(version.TheOnlyCPO?.Id.ToString(),  Is.EqualTo("DEGEF"));

            Connection("DE-XEV");

            Assert.That(version.TheOnlyCPO,                 Is.Null,  "There is a second one, by its connection.");

        }

        #endregion

    }

}
