package tether.companion;

import java.util.Locale;

/**
 * Pure LAN-only URL/host validation and human-readable rate/size formatting.
 * Ensures the tablet companion never opens or leaks traffic to public internet hosts.
 */
final class HostAddressValidator {
    private HostAddressValidator() {
    }

    static String stripScheme(String link) {
        if (link.startsWith("tether://")) return link.substring(9);
        if (link.startsWith("http://")) return link.substring(7);
        if (link.startsWith("https://")) return link.substring(8);
        return link;
    }

    static String screenUrl(String host, int port) {
        String address = host != null && host.indexOf(':') >= 0 ? "[" + host + "]" : host;
        return "http://" + address + ":" + port + "/";
    }

    static boolean isLocal(String link) {
        if (link == null) return false;
        String value = link.trim();
        if (value.isEmpty()) return false;
        String lower = value.toLowerCase(Locale.US);
        if ("about:blank".equals(lower) || lower.startsWith("data:")) return true;
        if (lower.startsWith("blob:")) return isLocal(value.substring(5));
        if (value.startsWith("tether://")) value = value.substring(9);

        int start = value.indexOf("://");
        if (start >= 0) {
            String scheme = value.substring(0, start);
            if (!"http".equalsIgnoreCase(scheme) && !"https".equalsIgnoreCase(scheme)) return false;
            value = value.substring(start + 3);
        }
        int slash = value.indexOf('/');
        if (slash >= 0) value = value.substring(0, slash);
        int query = value.indexOf('?');
        if (query >= 0) value = value.substring(0, query);
        int at = value.lastIndexOf('@');
        if (at >= 0) value = value.substring(at + 1);
        int colon = value.lastIndexOf(':');
        if (colon > 0 && colon > value.lastIndexOf(']')) value = value.substring(0, colon);
        if (value.startsWith("[") && value.endsWith("]")) value = value.substring(1, value.length() - 1);

        return isPrivateHost(value);
    }

    static boolean isPrivateHost(String host) {
        if (host == null || host.isEmpty()) return false;
        if ("localhost".equalsIgnoreCase(host)) return true;
        if (host.indexOf(':') >= 0) return isPrivateIpv6(host);

        String lower = host.toLowerCase(Locale.US);
        if (lower.endsWith(".local") || lower.endsWith(".lan")
                || lower.endsWith(".home") || lower.equals("home.arpa")
                || lower.endsWith(".home.arpa")) {
            return host.matches("^[A-Za-z0-9][A-Za-z0-9.-]{0,252}$");
        }

        if (!host.matches("^[0-9]{1,3}(\\.[0-9]{1,3}){3}$")) {
            return host.indexOf('.') < 0 && host.matches("^[A-Za-z0-9-]{1,63}$");
        }
        String[] parts = host.split("\\.");
        int[] octets = new int[4];
        for (int i = 0; i < 4; i++) {
            try {
                octets[i] = Integer.parseInt(parts[i]);
            } catch (NumberFormatException ignored) {
                return false;
            }
            if (octets[i] < 0 || octets[i] > 255) return false;
        }
        if (octets[0] == 127) return true;
        if (octets[0] == 10) return true;
        if (octets[0] == 192 && octets[1] == 168) return true;
        if (octets[0] == 172 && octets[1] >= 16 && octets[1] <= 31) return true;
        return false;
    }

    static boolean isPrivateIpv6(String host) {
        String lower = host.toLowerCase(Locale.US);
        if ("::1".equals(lower)) return true;
        return lower.startsWith("fe80:") || lower.startsWith("fc") || lower.startsWith("fd");
    }

    static String formatRate(double kbPerSecond) {
        if (kbPerSecond < 1) return "0 KB/s";
        if (kbPerSecond < 1024) return Math.round(kbPerSecond) + " KB/s";
        return String.format(Locale.US, "%.1f MB/s", kbPerSecond / 1024.0);
    }

    static String formatFileSize(long bytes) {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return Math.round(bytes / 1024.0) + " KB";
        return String.format(Locale.US, "%.1f MB", bytes / (1024.0 * 1024.0));
    }
}
