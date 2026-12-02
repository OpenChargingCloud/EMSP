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

using NUnit.Framework;

using cloud.charging.open.protocols.WWCP.Node.CommandLine;

#endregion

namespace cloud.charging.open.EMSP.Tests
{

    /// <summary>
    /// The .socket unit --systemd-socket writes for an EMSP: the ports every
    /// node has, and the WebSocket port of OCPI where --ocpi-socket asks.
    /// </summary>
    public class SystemdSocketTests
    {

        #region (private static) SocketUnitOf(Arguments)

        /// <summary>
        /// The .socket unit the given command line writes, as EMSPCLI writes it.
        /// </summary>
        private static String SocketUnitOf(params String[] Arguments)
        {

            var usage      = new NodeUsage("EMSPCLI", EMSP.EMSPKind, EMSP.DefaultHTTPPort, "libs/EMSP/EMSP/Frontend");
            var arguments  = NodeArguments.Parse(Arguments);
            var unit       = new StringWriter();

            Assert.That(arguments.Refused(usage, Out: unit, MoreListens: EMSP.SystemdListensOf(arguments.Rest)), Is.EqualTo(0), unit.ToString());

            return unit.ToString();

        }

        #endregion


        #region WithoutTheSwitch_TheWebSocketPortOfOCPI_IsNotHeld()

        /// <summary>
        /// Without --ocpi-socket the unit holds the web interface and SSH, and
        /// not 2359: the WebSocket server is switched off where the file says
        /// nothing, and a socket nobody takes is a warning at every start.
        /// </summary>
        [Test]
        public void WithoutTheSwitch_TheWebSocketPortOfOCPI_IsNotHeld()
        {

            var unit = SocketUnitOf("--systemd-socket", "--any");

            Assert.Multiple(() => {
                Assert.That(unit, Does.Contain("ListenStream=2355\n").Or.Contain("ListenStream=2355\r\n"));
                Assert.That(unit, Does.Contain("ListenStream=22355"));
                Assert.That(unit, Does.Not.Contain("2359"));
            });

        }

        #endregion

        #region WithTheSwitch_TheWebSocketPortOfOCPI_IsHeld_OnEveryAddress(Any)

        /// <summary>
        /// With --ocpi-socket the unit holds 2359 as well, on every address with
        /// --any and without it alike: the WebSocket server listens on every
        /// address where the file names none.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public void WithTheSwitch_TheWebSocketPortOfOCPI_IsHeld_OnEveryAddress(Boolean Any)
        {

            var unit  = Any
                            ? SocketUnitOf("--systemd-socket", "--any", "--ocpi-socket")
                            : SocketUnitOf("--systemd-socket",          "--ocpi-socket");

            var lines = unit.Split('\n').Select(line => line.TrimEnd('\r')).ToArray();

            Assert.Multiple(() => {
                Assert.That(lines, Does.Contain("ListenStream=2359"));
                Assert.That(lines, Does.Contain(Any ? "ListenStream=2355" : "ListenStream=127.0.0.1:2355"));
                Assert.That(lines.Count(line => line.Contains("2359")), Is.EqualTo(1));
            });

        }

        #endregion

        #region TheSwitch_SaysNothing_ToTheServiceUnit()

        /// <summary>
        /// --ocpi-socket on the command line of --systemd-unit is carried into
        /// ExecStart=, where the EMSP takes it and does nothing; the unit grants
        /// no capability for 2359, which is above 1024.
        /// </summary>
        [Test]
        public void TheSwitch_SaysNothing_ToTheServiceUnit()
        {

            var usage      = new NodeUsage("EMSPCLI", EMSP.EMSPKind, EMSP.DefaultHTTPPort, "libs/EMSP/EMSP/Frontend");
            var arguments  = NodeArguments.Parse([ "--systemd-unit", "--any", "--ocpi-socket" ]);
            var unit       = new StringWriter();

            Assert.That(arguments.Refused(usage, Out: unit, MoreListens: EMSP.SystemdListensOf(arguments.Rest)), Is.EqualTo(0), unit.ToString());

            var lines = unit.ToString().Split('\n').Select(line => line.TrimEnd('\r')).ToArray();

            Assert.Multiple(() => {
                Assert.That(lines.Single(line => line.StartsWith("ExecStart=")),  Does.EndWith(" --any --ocpi-socket"));
                Assert.That(lines,                                                 Does.Contain("CapabilityBoundingSet="));
            });

        }

        #endregion

        #region SystemdListensOf_IsEmpty_WithoutTheSwitch()

        [Test]
        public void SystemdListensOf_IsEmpty_WithoutTheSwitch()
        {
            Assert.That(EMSP.SystemdListensOf([]),                     Is.Empty);
            Assert.That(EMSP.SystemdListensOf([ "--ocpi-socket" ]),    Is.EqualTo(new[] { "ListenStream=2359" }));
        }

        #endregion

    }

}
