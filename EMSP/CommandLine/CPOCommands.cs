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

using cloud.charging.open.protocols.WWCP.Node.CommandLine;

#endregion

namespace cloud.charging.open.EMSP.CommandLine
{

    /// <summary>
    /// 'cpos': where the WebSocket server of OCPI is, and every CPO that
    /// connects to it - its connection, what it signs in with, and whether it
    /// is connected - and the CPOs this EMSP connects to.
    /// </summary>
    public class CPOsCommand(EMSPCLI CLI) : MessageServerCommand(CLI, CommandName, () => CLI.EMSP.OCPIServer, EMSPAccess.Partners)
    {

        /// <summary>
        /// What the command is typed as.
        /// </summary>
        public const String CommandName = "cpos";

    }


    /// <summary>
    /// 'cpoKeys': the SSH keys the CPOs sign in to OCPI over SSH with.
    /// </summary>
    public class CPOKeysCommand(EMSPCLI CLI) : MessageServerKeysCommand(CLI, CommandName, () => CLI.EMSP.OCPIServer, EMSPAccess.Partners)
    {

        /// <summary>
        /// What the command is typed as.
        /// </summary>
        public const String CommandName = "cpoKeys";

    }


    /// <summary>
    /// 'cpoPins': the key pins the CPOs sign in to the WebSocket port of OCPI with.
    /// </summary>
    public class CPOPinsCommand(EMSPCLI CLI) : MessageServerPinsCommand(CLI, CommandName, () => CLI.EMSP.OCPIServer, EMSPAccess.Partners)
    {

        /// <summary>
        /// What the command is typed as.
        /// </summary>
        public const String CommandName = "cpoPins";

    }

}
