# Strom 5: sign-in

## What this is

The [core](strom_core_reference.md) acts for accounts, but does not specify how a user authenticates as one. This document does: an account's password is stored as a hash, a login and a password are exchanged for a token, the token represents the account until it expires or is no longer valid, and password-guessing attempts are limited and recorded for the audit log. It adds to the core and to [Persistence](strom_persistence.md): who writes `Strom.Password` and what it holds (L1), and a key in the store's file that backups leave out (L4).

It is written for those who build sign-in and the Gateway, which signs clients in through it, and for those who operate servers: who set up the first administrator, restore backups, and read the audit log.

Its decisions are confirmed, and it is built: in the kernel (`Strom`), with the token key in the store (`Strom.Sqlite`), and with the tests listed under [Testing the laws](#testing-the-laws). The times were measured with .NET 10 on an AMD Ryzen 5 5500, a six-core processor.

### How to read it

As in the core, the numbered statements (L1, L2, ...) are the laws, and the text and tables around them define the terms that the laws use. The items under *What follows* are consequences of the laws.

---

## Passwords

**L1.** `Strom.Password` holds a **hash** of the account's password, as a `Secret`, and never the password. No account writes it. A password is set with the action `Strom.SetPassword` and changed with `Strom.ChangePassword`, which requires the current password; both actions act as the server, so A3 binds them. A new password has 15 to 1024 characters, counted as Unicode code points.

| A password's hash | |
|---|---|
| Text | `pbkdf2-sha256$600000$<salt>$<hash>`: the iterations, then the salt and the hash in base64 |
| Salt | 16 random bytes |
| Hash | 32 bytes of PBKDF2 with HMAC-SHA256 and 600 000 iterations, over the password in UTF-8 |

| Action | Permission | Arguments | |
|---|---|---|---|
| `Strom.SetPassword` | `Strom.ManageAccounts` | `Strom.NewPassword` | For those who manage the account, who need everything that the account can do (A3) |
| `Strom.ChangePassword` | `Self` | `Strom.CurrentPassword`, `Strom.NewPassword` | For the account itself. A wrong current password is refused (`Strom.WrongPassword`) and counted (L5). |

The program that sets up the server gives the first administrator a hash generated with `Passwords.Hash`, which it writes as the server. A tool that recovers a forgotten password does the same ([Running a server](strom_running.md)).

### What follows

- **No one reads a password,** not even the server, which holds only the hash. Those who see an account read whether it has one (V3), and the log records that the password was set or changed, and by whom, but never the hash (P4).
- **A copy of the file reveals no hash without the keys,** because the hash is sealed like any secret (P5).
- **Each password that is set gets a new salt,** so the same password set twice produces two different hashes, and two accounts with the same password have different hashes.
- **A hash records the number of iterations it was generated with,** because the number is part of its text. A server that uses more iterations still verifies older hashes, and each account gets the new number with its next password.
- **A password is compared as it was typed.** No text is normalized ([values and names](strom_values_and_names.md)): `é` as one character and `e` followed by a combining accent make two different passwords, as in Strom 4.
- **An account created without a password cannot sign in** until one is set, and does not count for A4.
- **A value of `Strom.Password` that is not a hash of this form signs no one in,** and `Strom.ChangePassword` refuses every current password against it. Only the server can have written such a value, for example a program that wrote a password in place of its hash; those who manage the account then set a new password. A4 counts the value as a password, just as it counts the hash of a random password that nobody was told: ensuring that someone knows the password is the responsibility of the program that sets it, and no law can check that.
- **A hash takes about 70 ms of CPU time:** 68 ms on the test machine. Setting a password costs one hash and changing it costs two, in the handler, outside the commit lock.

---

## Signing in

**L2.** A **sign-in** presents a login and a password, and receives a token (L3) if the one account whose login equals the given login in lower case is enabled and has the hash of that password. Every other attempt receives the same refusal (`Strom.NotSignedIn`), after the same work: the password is hashed even where no account has the login, or where the account has no password.

The login is converted to lower case with `ToLowerInvariant`, which is how `Strom.LoginWithoutCapitals` checks logins; nothing else in it changes. A sign-in also presents the client's IP address, for L5 and L7.

### What follows

- **Neither the answer nor its timing reveals** whether a login exists, whether its account is enabled, or whether the account has a password. A sign-in to a disabled account with the correct password is refused like one with a wrong password.
- **At startup, the server generates one hash** of a random password, against which attempts are checked where there is no hash, so that even the first such attempt takes as long as the others.
- **A sign-in makes no commit.** It writes nothing and never waits for the disk: it costs one hash.
- **A login that two accounts share signs in neither of them.** `Strom.OwnLogin` prevents a login from being given twice, but what is broken when the server starts is accepted as it is (R2).
- **White space around a login is part of the login,** because only capital letters are changed. Clients may trim it before they send a login.

---

## Tokens

**L3.** A **token** identifies an account, the time at which the account signed in, and when the token expires: 8 hours after the token was issued, and never later than 7 days after the sign-in. It is signed with the token key (L4), together with the account's hash. A token is **valid** until it expires, as long as its account exists, is enabled, and has the hash that the token was signed with. A sign-in starts a **session**: renewing a valid token issues a new token of the same session, which expires 8 hours later, within the same 7 days.

| A token | |
|---|---|
| Text | The bytes below in base64url, without padding: 87 characters. Numbers are encoded most significant byte first. |
| Version | 1 byte: `1` |
| Account | The account's id, 16 bytes (W5) |
| Signed in | The time of the sign-in, in seconds since 1970: 8 bytes |
| Expires | In seconds since 1970: 8 bytes |
| Signature | HMAC-SHA256 with the token key, over the bytes above and the account's hash as text: 32 bytes |

**L4.** The **token key** is 256 random bits, which are stored with the facts, sealed like a secret (P5). The store generates a key if one does not already exist, and a backup contains none (P8), so a server started from a backup has a new key, as does a server whose store is opened to end every session. A server that is given no key generates one at startup.

Sign-in is part of the kernel, because the actions of L1 also hash passwords and count failures:

| | |
|---|---|
| `Engine.SignInAsync(login, password, address)` | A token and when it expires (L2); or a refusal, with when to try again if a count throttles the attempt or too many attempts are waiting (L5, L6) |
| `Engine.AccountOf(token)`; `Engine.AccountOf(token, out expires)` | The account for which the token is currently valid, or null (L3); the second overload also returns when the token expires, for the Gateway (its G3) |
| `Engine.Renew(token)` | A token of the same session and when it expires, or null if the token is not valid (L3) |
| `Passwords.Hash(password)` | A hash for `Strom.Password` (L1) |
| `Server.SignIn` | Settings: `TokenKey`, which the program that starts the server reads from the store; `TokenLifetime`, 8 hours; `SessionLifetime`, 7 days, or none; `Hashing`, two at a time; and `Recorded`, which receives each record (L7) |
| `SqliteStore.TokenKey`; `OpenAsync(..., endSessions)` | The token key (L4); opening the store with a new token key |

### What follows

- **A session ends** when its account's password is set or changed, even to the same password, because the hash is new; when the account is deleted; when the token key is replaced; after 8 hours without renewal; and 7 days after its sign-in. A user who suspects that one of their tokens was stolen changes their password, and an administrator ends another account's sessions by setting its password.
- **Disabling an account suspends its sessions.** Its tokens are refused while the account is disabled, and are valid again if it is enabled before they expire. A disabled account sees nothing in the meantime anyway (A1).
- **Changing an account's login ends no session,** because a token identifies the account, not the login.
- **Restoring a backup ends every session,** because the server has a new token key: no token that was invalidated after the backup was made becomes valid again, even though the backup restores the hashes of that time. Everyone signs in again, and clients start anew anyway (P8).
- **A session survives server restarts,** because the key is in the file. An unattended client, such as a video wall, stays signed in for 7 days without storing a password.
- **A store opened with `forgetLost`, without the secrets key that sealed the token key,** generates a new token key, and every session ends (P6).
- **A copy of the file made by any means other than `BackupAsync`,** such as a disk snapshot, contains the key, and restoring it brings back the sessions that have ended since. A store restored from such a copy is opened to end every session.
- **The server holds no list of sessions.** A token carries everything that is checked, so nothing is written at a sign-in and nothing has to be cleaned up. The Gateway is responsible for reporting which clients are connected.
- **Only the server interprets a token.** Clients treat it as opaque, and store it as they receive it, together with its expiry time. Whoever holds a token can read the account's id and the times in it, which do not help anyone forge another.
- **A token is verified in about 2 µs,** with no hash and no disk access: 2.0 µs on the test machine, of which 0.5 µs is the HMAC and 0.9 µs is reading the account.

---

## Limits on attempts

**L5.** Failed sign-ins are **counted**. A count with too many failures **throttles** attempts for a while: they are refused at once (`Strom.Throttled`), without a hash, and are not counted. An IP address is **known** for a login that signed in from it within the last 30 days, and attempts for that login from that address count only for the login and the address.

| Count | Throttles | Resets |
|---|---|---|
| A login and an address | After 5 consecutive failures: for 1 second after the last, and twice as long after each further failure, up to 15 minutes | After a successful sign-in of the login from the address, or after 24 hours without a failure |
| An address, across the logins it is not known for | With 20 failures within the last 15 minutes: for 1 second after the last, and twice as long with each further failure, up to 15 minutes | As its failures become older than 15 minutes; a successful sign-in changes nothing |
| A login, across the addresses not known for it | With 50 failures within the last 15 minutes: for 1 minute after the last | As its failures become older than 15 minutes |
| An account's wrong current passwords in `Strom.ChangePassword` | As for a login and an address | After a success, or after 24 hours without a failure |

An IPv6 address is counted by its first 64 bits, and an IPv4-mapped IPv6 address as IPv4. Counts and known addresses are only in memory: at most 100 000 counts of each kind, and 20 known addresses for each login, with the least recently used forgotten first.

**L6.** At most **two passwords are hashed at a time.** The others wait, with sign-ins from known addresses and the actions of L1 served first. While 100 are waiting, a sign-in is refused at once (`Strom.Busy`).

### What follows

- **About 100 guesses a day** for one login from one address, 1 800 from one address across many logins, and 4 800 for one login from many addresses, as in Strom 4.
- **An attack does not lock users out of the addresses they sign in from,** because an address known for a login is throttled only by the count for that login and that address. There, an attack can lock out only one login at a time, by failing on that login. From a new address, or after a restart, users wait until the attack stops.
- **A throttled attempt reveals nothing,** because no password is checked: a guess made while throttled cannot succeed.
- **A successful sign-in does not reset the failure counter for an IP address,** so an attacker cannot clear it by signing in to an account of their own between guesses.
- **An attacker with a stolen session can prevent its owner from changing their password,** by failing on the current password, but cannot prevent the owner from signing in, which is counted separately. An administrator who sets the password ends that session.
- **A restart forgets every count and every known address.**
- **The server verifies 20 to 30 passwords a second,** two at a time: 20 to 29 on the test machine. A sign-in waits at most about 4 seconds for its turn, behind 100 others, and a sign-in refused because too many are waiting is told to try again after about that long, estimated from the hash generated at startup (L2).
- **Hashing blocks nothing else:** it runs outside the commit lock, and the other cores remain free.

---

## Records

**L7.** Each sign-in whose password is hashed, and the first attempt that each count throttles in each throttling period, gets a **record** for the audit log: when it happened, from which IP address, and how it ended. It ended either signed in or refused, and if refused, why: no account has the login, the account has no password, the account is disabled, the password is wrong, or which count throttled it. Where an account has the login, the record names the account and its login. A record never contains a password, nor a login that no account has.

### What follows

- **The log shows every sign-in and every failure,** but of the attempts that a count throttles, only the first in each period, so that the log does not grow with an attack.
- **A login that no account has is not recorded,** because people type their password into the login field by mistake.
- **Attempts refused because too many are waiting are not recorded.** They belong in the server's own logs ([Running a server](strom_running.md)).
- **A record is not a commit.** Where records of calls are stored, who reads them, and for how long are questions for Audit (Persistence's open question 2).
- **Setting or changing a password is a commit,** with an audit record like that of any action (P4), and a refused call of either action is recorded by the Gateway.

---

## Testing the laws

Sign-in is tested against the laws, like the kernel, in `Strom.Tests`, and the token key is tested with the store, in `Strom.Sqlite.Tests`:

| Test | Checks |
|---|---|
| Passwords are set with both actions and by the server, the same password twice, and the world, the file and the log are searched for them. | `Strom.Password` holds a hash of the form above and never the password, with a new salt each time, and the log contains `true` where it changed (L1) |
| An account writes `Strom.Password`, an account sets the password of an account that can do more than it can, and an owner gives a wrong current password. | Each attempt is refused, and the wrong password is counted (L1) |
| New passwords of 14, 15, 1024 and 1025 characters are set, including characters outside the Basic Multilingual Plane. | Those of 14 and of 1025 code points are refused (L1) |
| Sign-ins with the correct password, with capital letters in the login, with a wrong password, with a login that no account has, to a disabled account, to an account without a password, with a login that two accounts share, and with white space around the login. | The first two receive tokens, and the others receive the same refusal, each after a hash (L2) |
| Values of `Strom.Password` that are not hashes of this form: a plain password, and hashes with 0 and -1 iterations, with text that is not base64, and of another method. | None of them signs anyone in (L1) |
| The same attempts are timed, 20 times each. | The medians of the different kinds are within 10 % of each other (L2) |
| Tokens are verified as issued, after 8 hours, after renewals for 7 days, after a password is set, changed, and changed to the same password, after a delete, a disable and a re-enable, after a restart, a restored backup, a lost key and a store opened to end every session, and with one byte changed. | Each is valid or not, as L3 and L4 specify |
| Failures under each count, including from IPv6 addresses, with a clock that the test advances, and more counts and known addresses than the limits allow. | Throttling starts, doubles, stops and resets as the table of L5 specifies; addresses known for a login are throttled only by the count for that login and that address; a throttled attempt is answered at once, without a hash, and is not counted; an IPv6 address is counted by its first 64 bits, and a mapped IPv4 address as IPv4; the least recently used entries are forgotten first |
| Wrong current passwords are given to `Strom.ChangePassword` repeatedly. | Its count throttles them, and sign-in continues to work (L5) |
| 300 simultaneous sign-ins, from known and unknown addresses. | At most two are hashed at a time, known addresses first, and while 100 are waiting the next one is refused at once (L6) |
| Attempts of every kind, and a count that throttles many. | A record for each attempt that is hashed and for the first throttled attempt in each period, with a login only where an account has it, and no password in any record (L7) |
| A hash, a sign-in and a token verification are timed. | Each takes at most three times what this document states |
| Statements are removed from sign-in's code, one at a time (mutation testing). | At least one test fails for each, except for statements that guard against conditions that no test here can produce |

Of 104 statements removed from sign-in's code or changed, one at a time, including the store's code for the token key, all but three made at least one test fail. Those three guard against conditions that no test here can produce: a comparison of hashes whose timing would reveal how much of a hash matched; the token key in a journal that SQLite would write to disk while it deletes the key from a backup; and another value sealed without a binding, which could then be unsealed as the token key.

---

## Decisions

All of these decisions are confirmed. Those that keep a decision of Strom 4 say so.

| Decision | Why | What it costs, and what changing it takes |
|---|---|---|
| **PBKDF2 with HMAC-SHA256 and 600 000 iterations,** which OWASP recommends where PBKDF2 is used. Strom 4 used ASP.NET Core's `PasswordHasher`: 100 000 iterations with HMAC-SHA512. | .NET includes it without an additional package. NIST permits it, and it has implementations validated under FIPS 140, which some customers require. | About 70 ms of CPU time for each hash. A stolen hash is cheaper to crack on GPUs than an Argon2id hash, which OWASP recommends first and .NET does not include: a package could add it, because a hash names its method. |
| **Only the server writes `Strom.Password`,** through two actions. | The server generates the hash from the password: a hash generated by a client would itself act as a password. A3 already binds actions that act as the server, so whoever sets a password still needs everything that the account can do. | A client sets a password with an action, not the way it writes other properties. |
| **15 to 1024 characters,** with no composition rules and no expiry. Strom 4 required 12, a setting. | NIST SP 800-63B-4 requires 15 where a password is the only factor, as it is here, counts code points, and forbids composition rules and expiry. | Users type longer passwords. A setting could lower the minimum, and adding one later would break nothing. |
| **No credential stamp:** a token is signed together with the account's hash. Strom 4 stored a stamp beside the hash, and changed it when a password was set or changed, when a user was disabled or deleted, and on `endSessions`. | Setting or changing a password ends the sessions, with nothing more to write or store. | There is no `endSessions`: users end their own sessions by changing their password, to the same password if they like, and another account's sessions by setting its password. |
| **Disabling an account suspends its sessions** rather than ending them. | A write of `Strom.Enabled` does nothing except write it, like every write in the core. Ending sessions permanently would need a fact that every disabling also writes, which every client would have to know about. | An account that is enabled again within 8 hours has its sessions back, so whoever disables an account because a token was stolen also sets its password. |
| **Tokens last 8 hours, and are renewed within sessions of 7 days,** as in Strom 4. Both durations are settings. | An unattended client stays connected for days without storing a password, and a stolen token remains valid for 8 hours unless it is renewed, and never beyond its session. | Clients renew their tokens while connected (Gateway). |
| **The token key is stored with the facts, but not in backups.** Strom 4 stored it outside the database, and it was replaced by hand when a backup was restored. | A restored backup ends every session by itself, with no manual step to forget, and there is no key to manage besides the secrets keys. Sessions survive restarts. | Persistence stores one more value, and leaves it out of backups. A copy made by other means contains it (L4). Storing the key outside the database again would bring back the manual step at a restore. |
| **Throttling as in Strom 4,** with fixed numbers rather than settings, and with `Strom.ChangePassword` counted for the account alone. | Guessing is slowed both from one address and from many, and an attack does not lock users out of their known addresses. | A restart forgets the counts. An attacker with a stolen session can prevent its owner from changing their password for a while (L5). |
| **Each sign-in that is hashed is recorded,** and so is the first attempt that a count throttles in each period, as in Strom 4. | The log shows who signed in from where, and who tried, without growing with an attack. | The other throttled attempts appear only in the server's own logs. |

---

## Open questions

1. **A second factor,** such as one-time codes or security keys, which Strom 4 did not have either. Where a second factor is used, NIST requires passwords of at least 8 characters rather than 15.
2. **A blocklist of passwords,** as NIST requires: common passwords, and those known from breaches. Strom 4 had none. It would need a list that is kept up to date, or an external service to query.
3. **Accounts managed by another system,** such as Active Directory or OpenID Connect, which Strom 4 did not support either: whether an account could sign in without a password, on the authentication of that system.

---

## Not in this document

| What | Where |
|---|---|
| How a client sends its login and password and receives its token, over HTTPS only; how a connection presents its token, renews it, and is closed once the token is no longer valid; whether a connection that changed its password continues, signed in again with the new one | Gateway |
| The client's IP address: that of the connection or, behind proxies that the server trusts, the one from `X-Forwarded-For`; and that tokens in the query string are never logged | Gateway |
| Where records are stored, who reads them, and for how long | Audit |
| Where the secrets keys that seal the token key are stored; setting up the first administrator, and a tool that recovers a forgotten password | [Running a server](strom_running.md) |

---

## Where Strom 4's sign-in went

| Strom 4 | Strom 5 |
|---|---|
| `Credentials`: a hash made by ASP.NET Core's `PasswordHasher`, and a credential stamp, never returned | `Strom.Password` holds a hash of its own form (L1), sealed on disk (P5); there is no stamp (L3) |
| `SetPassword` of users and of superadmins, which needs `UserManagement` and holding the user's access | `Strom.SetPassword`, which needs `ManageAccounts`; A3 asks for the rest (L1) |
| `changePassword`, an operation of the gateway, which gave its connection a new token | `Strom.ChangePassword`, an action (L1); whether its connection continues is specified by the Gateway |
| `IEngineScope.SetPasswordAsync`, for installation and recovery tools | The server writes a hash generated with `Passwords.Hash` (L1) |
| `SetLogin`, `SetEnabled` | Writes of `Strom.Login` and `Strom.Enabled`, which A3 binds (core) |
| At least 12 characters (a setting) and at most 1024, with no kinds and no expiry | 15 to 1024 code points, with no kinds and no expiry (L1) |
| Logins unique regardless of case, in form C and without surrounding white space; `POST /login` normalized the given login accordingly | Logins unique and in lower case (core); sign-in converts the given login to lower case, and changes nothing else (L2) |
| The same answer, after a hash, for an unknown login, a wrong password, a user without a password and a disabled one | The same (L2) |
| Tokens signed with HMAC-SHA256, naming the user, the stamp and the time of sign-in; 8 hours, and sessions of 7 days | The same, signed together with the account's hash in place of a stamp (L3) |
| `renewToken` | Renewing (L3), on a connection (Gateway) |
| `endSessions` | Changing one's password, to the same one if one likes (L3) |
| Disabling or deleting a user revokes their tokens | Deleting ends the sessions, and disabling suspends them (L3) |
| A signing key generated at installation and stored outside the database, replaced by hand when a backup is restored | The token key, stored with the facts but in no backup (L4) |
| Failures counted under three keys, with known addresses; `changePassword` under keys of its own | The same counts (L5), with `Strom.ChangePassword` counted for the account alone |
| Throttling numbers that are settings | Fixed (L5) |
| At most 2 hashes at a time, those from known addresses first; 503 when 100 wait | The same (L6); how the refusal is answered is specified by the Gateway |
| The client's address from `X-Forwarded-For` behind trusted proxies; IPv6 by its first 64 bits | Counting by 64 bits (L5); determining the address is specified by the Gateway |
| Audit records `Strom.Audit.Login`, `ChangePassword` and `EndSessions`, with the login where an account has it, and the address; the first attempt throttled under a key in each period | Records of sign-ins (L7); a password set or changed is a commit with its record (P4), and a refused call is recorded by the Gateway |
| A superadmin without a password does not count as one who can sign in | A4 (core) |
| Tokens in the query string are never logged | Gateway |
