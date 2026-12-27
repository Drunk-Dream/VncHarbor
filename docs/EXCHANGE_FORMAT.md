# Connection exchange format (version 1)

VncHarbor exchanges connections using UTF-8 JSON, separate from the portable application's internal storage. A file can be an unencrypted profile-only export or a passphrase-encrypted export. Neither form contains local profile/group/credential identifiers, sessions, previews, timestamps, or diagnostic logs. Unencrypted files disclose connection names, endpoints, usernames, and other settings; treat them as sensitive. Import does not connect automatically.

## Profile-only document

The top-level object has exactly these members (member order is not significant):

```json
{
  "format": "VncHarbor-connections",
  "version": 1,
  "encrypted": false,
  "connections": [
    {
      "name": "Example workstation",
      "host": "sample.example",
      "port": 5900,
      "group": "Lab",
      "favorite": true,
      "username": null,
      "quality": null,
      "compression": null,
      "viewOnly": null
    }
  ]
}
```

Each profile requires every field shown. Names and group names follow the connection catalogue's naming rules; a null group means ungrouped. Host and port follow the application's host validation and TCP port range (1–65535). Quality/compression are null or integers 0–9. View-only is null or Boolean; null optional Viewer settings retain automatic/default behavior. Username is a string or null. A standard export omits passwords and password-presence flags entirely. Imports with duplicate names, including collisions within the file, require explicit conflict resolution. Group names are reused case-insensitively. Identifiers are generated on import, not accepted from the file.

## Encrypted document

The top-level object has exactly the following fields:

| Field | Value |
| --- | --- |
| `format` | `VncHarbor-connections` |
| `version` | 1 |
| `encrypted` | true |
| `kdf` | `PBKDF2-HMAC-SHA256` |
| `iterations` | 600000 |
| `cipher` | `AES-256-GCM` |
| `salt` | Base64, 16 random bytes |
| `nonce` | Base64, 12 random bytes |
| `tag` | Base64, 16 bytes |
| `ciphertext` | Base64, encrypted payload |

The user-chosen passphrase is encoded as UTF-8 without trimming or normalization. PBKDF2-HMAC-SHA256 derives a 32-byte key from the passphrase and salt using exactly 600,000 iterations. AES-256-GCM encrypts and authenticates the entire payload. The associated data is the UTF-8 bytes of the exact literal `VncHarbor-connections/v1|PBKDF2-HMAC-SHA256|600000|AES-256-GCM` (no trailing newline). New independent random salt and nonce are generated for each export. Algorithm identifiers, lengths and work factor are checked before key derivation. Authentication failure prevents reading the payload.

The decrypted payload is a JSON object with only the `connections` array, using the profile schema above. Each encrypted profile may contain one extra field, `password`, holding Base64-encoded UTF-8 password bytes. This field is allowed only inside the authenticated payload and is absent for profiles with no saved password. It is not a standalone password encryption method. Export fails if a requested existing credential cannot be read. No decrypted payload or key is written to disk; temporary buffers are cleared when no longer needed. The user retains responsibility for protecting the separate passphrase.

## Validation and bounds

Version 1 rejects unknown or duplicate JSON members, unknown versions/algorithms, invalid field types or ranges, and malformed JSON or credentials. File size is at most 16 MiB (including the complete encrypted envelope). An exchange contains 1–5000 profiles; text fields are limited to 4096 UTF-16 code units. Encrypted export passphrases have length 8–1024 UTF-16 code units; import accepts nonempty passphrases up to the same maximum. Passwords are nonempty, well-formed Unicode, without NUL, and at most 1280 UTF-16 code units (the current Windows generic credential storage limit). Passphrases must also be well-formed Unicode without NUL. A password never appears in a profile-only file. The entire document is parsed and validated before any catalogue or credential change is attempted.

Cryptographic primitives are the native .NET [PBKDF2](https://learn.microsoft.com/dotnet/api/system.security.cryptography.rfc2898derivebytes.pbkdf2) and [AES-GCM](https://learn.microsoft.com/dotnet/api/system.security.cryptography.aesgcm) APIs. A new incompatible schema or algorithm suite requires an explicitly supported format version; arbitrary work factors and caller-selected algorithms are not accepted in version 1.
