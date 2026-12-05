// Workaround for @matter/nodejs on Windows: NodeJsUdpSocket reports the numeric IPv6 scope ID (e.g. "25") as the
// source interface of incoming packets, while NodeJsNetwork looks interfaces up in os.networkInterfaces() by name
// (e.g. "Wi-Fi"). Without resolving scope IDs back to interface names, MdnsServer silently drops every incoming
// mDNS query on Windows.
import { NodeJsNetwork } from "@matter/nodejs";
import os from "node:os";

let patched = false;

export function resolveWindowsInterface(netInterface, interfaces = os.networkInterfaces()) {
    if (netInterface === undefined || Object.hasOwn(interfaces, netInterface)) {
        return netInterface;
    }

    for (const [name, entries] of Object.entries(interfaces)) {
        if (entries?.some(info =>
            (info.family === "IPv6" || info.family === 6)
            && info.address.startsWith("fe80::")
            && info.scopeid !== undefined
            && String(info.scopeid) === netInterface)) {
            return name;
        }
    }

    return netInterface;
}

export function patchWindowsNetwork() {
    if (patched || process.platform !== "win32") {
        return;
    }

    patched = true;

    const getIpMac = NodeJsNetwork.prototype.getIpMac;
    NodeJsNetwork.prototype.getIpMac = function (netInterface) {
        return getIpMac.call(this, resolveWindowsInterface(netInterface));
    };

    const getMulticastInterfaceIpv4 = NodeJsNetwork.getMulticastInterfaceIpv4;
    NodeJsNetwork.getMulticastInterfaceIpv4 = function (netInterface) {
        return getMulticastInterfaceIpv4.call(this, resolveWindowsInterface(netInterface));
    };

    const getNetInterfaceZoneIpv6 = NodeJsNetwork.getNetInterfaceZoneIpv6;
    NodeJsNetwork.getNetInterfaceZoneIpv6 = function (netInterface) {
        return getNetInterfaceZoneIpv6.call(this, resolveWindowsInterface(netInterface));
    };
}
