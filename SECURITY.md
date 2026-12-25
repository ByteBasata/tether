# Security Policy

## Reporting a vulnerability

Please report security issues privately through GitHub Security Advisories
("Report a vulnerability" on the repository Security tab) instead of opening a
public issue. Include the affected version, steps to reproduce, and the impact.
We aim to acknowledge reports within 72 hours and to ship a fix or mitigation
as soon as practical.

## Supported versions

| Version | Supported |
| --- | --- |
| 1.x (current) | Yes |
| Older builds | No |

## Security model

- **Local network only.** Every request is checked against loopback and the
  local adapter subnets (`LocalOnly`). No cloud, no accounts, no telemetry.
- **Firewall.** Inbound rules (TCP `8099`, TCP `5555`, UDP `8097`) apply to
  Windows Private and Domain profiles only. The outbound internet block covers
  every profile.
- **Pairing PIN.** Optional 4-6 digit PIN (generated PINs are 6 digits), constant-time
  comparison, HttpOnly `SameSite=Strict` session cookie. Wrong PINs on `/auth` and on the
  `X-Tether-Pin` header share one per-IP limit (5 failures trigger a lockout with
  exponential backoff: 30 s, 60 s, 2 min ... capped at 15 min; HTTP `429` carries
  `Retry-After`). Query-string PINs (`?pin=`) are rejected so the PIN never lands in history.
- **Headless CLI.** `tether discover` finds PCs on the local network and `tether info`
  prints this PC's address and ports without opening the desktop workspace.
- **Browser hardening.** Every response carries `CSP`, `X-Frame-Options: DENY`,
  `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer`,
  `Permissions-Policy`, `COOP` and `CORP`. Foreign `Host` (DNS rebinding) and
  foreign `Origin` (cross-site requests) are rejected with `403`.
- **View-Only gate.** Remote input routes return `403` when remote control is
  disabled. File routes resolve through `FileDropStore` (traversal-safe).

## Known limitations

- Traffic between PC and browser/tablet is plain HTTP on the local network;
  transport encryption is planned for a future release. Use Tether only on a
  trusted network and enable the pairing PIN on shared networks.
- The Windows network profile must be Private for the tablet to reach the PC;
  on Public networks the inbound firewall rules do not apply by design.
