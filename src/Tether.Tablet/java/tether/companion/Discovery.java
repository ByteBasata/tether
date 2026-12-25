package tether.companion;

import android.os.Handler;
import android.os.Looper;

import java.io.IOException;
import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.InetAddress;
import java.net.InterfaceAddress;
import java.net.NetworkInterface;
import java.net.SocketTimeoutException;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Enumeration;
import java.util.List;

/**
 * Finds the PC on the local network without a typed address.
 *
 * <p>The tablet broadcasts one short question on UDP 8097 and the PC answers
 * with the address and the port it serves the screen, the sound and the app
 * on. Nothing leaves the subnet: the question goes to the broadcast address of
 * every interface, and only the PC answers.</p>
 */
final class Discovery {
    static final int PORT = 8097;
    static final String QUESTION = "TETHER?";
    static final String ANSWER = "TETHER!";

    /** One PC that answered. */
    static final class Found {
        final String host;
        final int port;
        final String name;

        Found(String host, int port, String name) {
            this.host = host;
            this.port = port;
            this.name = name;
        }

        String screenUrl() {
            return "http://" + host + ":" + port + "/";
        }
    }

    /** Called on the main thread with the PC, or with null when none answered. */
    interface Callback {
        void done(Found found);
    }

    private Discovery() {
    }

    /** Looks for the PC in the background and hands the answer to the main thread. */
    static void find(final long timeoutMs, final Callback callback) {
        new Thread(new Runnable() {
            @Override
            public void run() {
                final Found found = look(timeoutMs);
                new Handler(Looper.getMainLooper()).post(new Runnable() {
                    @Override
                    public void run() {
                        callback.done(found);
                    }
                });
            }
        }, "tether-discovery").start();
    }

    /** Sends the question and returns the first answer, or null. */
    private static Found look(long timeoutMs) {
        DatagramSocket socket = null;
        try {
            socket = new DatagramSocket();
            socket.setBroadcast(true);
            socket.setSoTimeout(350);

            List<InetAddress> targets = broadcastTargets();
            byte[] question = QUESTION.getBytes("UTF-8");
            byte[] buffer = new byte[512];

            long deadline = System.currentTimeMillis() + timeoutMs;
            int round = 0;
            while (System.currentTimeMillis() < deadline) {
                if (round % 2 == 0) {
                    for (InetAddress target : targets) {
                        try {
                            socket.send(new DatagramPacket(question, question.length, target, PORT));
                        } catch (IOException ignored) {
                            // A network that refuses one broadcast may still
                            // accept the next one; the loop keeps asking.
                        }
                    }
                }
                round++;

                try {
                    DatagramPacket packet = new DatagramPacket(buffer, buffer.length);
                    socket.receive(packet);
                    Found found = parse(new String(packet.getData(), 0, packet.getLength(), "UTF-8"),
                            packet.getAddress().getHostAddress());
                    if (found != null) return found;
                } catch (SocketTimeoutException ignored) {
                    // Keep asking until the deadline.
                }
            }
        } catch (Exception ignored) {
            // No network, no permission, or no PC: the caller keeps the typed
            // address and says so. Discovery never breaks the screen.
        } finally {
            if (socket != null) socket.close();
        }

        return null;
    }

    /** Every broadcast address of this tablet, plus the global one. */
    private static List<InetAddress> broadcastTargets() {
        List<InetAddress> targets = new ArrayList<InetAddress>();
        try {
            Enumeration<NetworkInterface> interfaces = NetworkInterface.getNetworkInterfaces();
            while (interfaces != null && interfaces.hasMoreElements()) {
                NetworkInterface nic = interfaces.nextElement();
                if (!nic.isUp() || nic.isLoopback()) continue;
                for (InterfaceAddress address : nic.getInterfaceAddresses()) {
                    InetAddress broadcast = address.getBroadcast();
                    if (broadcast != null && !targets.contains(broadcast)) targets.add(broadcast);
                }
            }
        } catch (Exception ignored) {
            // The global broadcast below still covers the usual home network.
        }

        try {
            InetAddress any = InetAddress.getByName("255.255.255.255");
            if (!targets.contains(any)) targets.add(any);
        } catch (Exception ignored) {
            // Nothing else to try.
        }

        if (targets.isEmpty()) targets = Collections.emptyList();
        return targets;
    }

    /** Reads the answer of the PC, or null when the packet is not one. */
    static Found parse(String text, String fromHost) {
        if (text == null) return null;
        String[] lines = text.trim().split("\n");
        if (lines.length < 3 || !ANSWER.equals(lines[0].trim())) return null;

        String host = fromHost;
        int port = 8099;
        String name = "";
        for (String line : lines) {
            String value = line.trim();
            if (value.startsWith("host=")) host = value.substring(5).trim();
            else if (value.startsWith("port=")) {
                try {
                    port = Integer.parseInt(value.substring(5).trim());
                } catch (NumberFormatException ignored) {
                    port = 8099;
                }
            } else if (value.startsWith("name=")) {
                name = value.substring(5).trim();
            }
        }

        if (host == null || host.isEmpty()) return null;
        if (!MainActivity.isPrivateHost(host)) return null;
        if (port < 1 || port > 65535) port = 8099;
        return new Found(host, port, name);
    }
}
