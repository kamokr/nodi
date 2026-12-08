# Strom 5: sign-in

## What this is

The [core](strom_core_reference.md) acts for accounts, but does not say how anyone shows that they are one. This document does: an account's password is kept as a hash, a login and a password give a token, the token stands for the account until it expires or is no longer valid, and attempts to guess are limited and recorded for the audit log. It adds to the core and to [Persistence](strom_persistence.md): who writes `Strom.Password` and what it holds (L1), and a key that the store keeps and backups leave out (L4).

It is written for those who build sign-in and the Gateway, which signs clients in through it, and for those who run servers: who set up the first administrator, restore backups, and read the audit log.

Its decisions are confirmed, and it is built: in the kernel, `Strom`, and the token key in the store, `Strom.Sqlite`, with the tests of [Testing the laws](#testing-the-laws). The times were measured with .NET 10 on an AMD Ryzen 5 5500, a processor of six cores.

### How to read it

As in the core: the numbered statements (L1, L2, ...) are the laws, and the text and tables around them define their words. What stands under *What follows* are consequences.

---

## Passwords

**L1.** `Strom.Password` holds a **hash** of the account's password, as a `Secret`, and never the password. No account writes it. A password is set with the action `Strom.SetPassword` and changed with `Strom.ChangePassword`, which asks for the current one; both act as the server, so A3 binds them. A new password has 15 to 1024 characters, counted as Unicode code points.

| A password's hash | |
|---|---|
| Text | `pbkdf2-sha256$600000$<salt>$<hash>`: the iterations, then the salt and the hash in base64 |
| Salt | 16 random bytes |
| Hash | 32 bytes of PBKDF2 with HMAC-SHA256 and 600 000 iterations, over the password in UTF-8 |

| Action | Permission | Arguments | |
|---|---|---|---|
| `Strom.SetPassword` | `Strom.ManageAccounts` | `Strom.NewPassword` | For those who manage the account, who need all that it can do (A3) |
| `Strom.ChangePassword` | `Self` | `Strom.CurrentPassword`, `Strom.NewPassword` | For the account itself. A wrong current password is refused (`Strom.WrongPassword`) and counted (L5). |

The program that sets up the server gives the first administrator a hash made with `Passwords.Hash`, which it writes as the server, and so does a tool that recovers a forgotten password (Hosting).

### What follows

- **No one reads a password,** not even the server, which keeps only the hash. Those who see an account read that it has one (V3), and the log records that it was set or changed, and by whom, never the hash (P4).
- **A copy of the file holds no hash without the keys,** as it is sealed like any secret (P5).
- **Each password set gets a new salt,** so the same password set twice gives two hashes, and two accounts with the same password have different ones.
- **A hash keeps the iterations it was made with,** as they are in its text. A server that makes more still checks the older hashes, and each account gets the new number with its next password.
- **A password is compared as it was typed.** No text is normalized ([values and names](strom_values_and_names.md)): `é` as one character and as `e` with a combining accent make two passwords, as in Strom 4.
- **An account made without a password cannot sign in** until one is set, and does not count for A4.
- **A value of `Strom.Password` that is not a hash of this form signs nobody in,** and `Strom.ChangePassword` refuses every current password for it. Only the server could have written it, such as a program that wrote a password in place of its hash; those who manage the account set a new one. A4 counts it as a password, as it counts the hash of a random one that nobody was told: that someone knows the password is for the program that sets it, and no law can check that.
- **A hash takes about 70 ms of a processor:** 68 ms here. Setting a password costs one, and changing it two, in the handler, outside the commit lock.

---

## Signing in

**L2.** A **sign-in** gives a login and a password, and gets a token (L3) if the one account whose login is the given one in small letters is enabled, and has the hash of that password. Every other attempt gets the same refusal (`Strom.NotSignedIn`), after the same work: the password is hashed even where no account has the login, or where it has no password.

The login is made small as `ToLowerInvariant` makes it, which is how `Strom.LoginWithoutCapitals` judges logins; nothing else in it changes. A sign-in gives the client's address too, for L5 and L7.

### What follows

- **Neither the answer nor its time tells** whether a login exists, whether its account is enabled, or whether it has a password. A disabled account given its right password is refused like a wrong one.
- **A server's start makes one hash,** of a random password, against which attempts are checked where there is no hash, so that the first of them takes as long as the others.
- **A sign-in makes no commit.** It writes nothing and waits for no disk: it costs a hash.
- **A login that two accounts have signs in neither.** `Strom.OwnLogin` keeps a login from being given twice, but what is broken when the server starts is accepted as it is (R2).
- **White space around a login is part of it,** as nothing but capitals is changed. Clients may take it away before they send a login.

---

## Tokens

**L3.** A **token** names an account, the time at which it signed in, and when the token expires: 8 hours after it was made, and never later than 7 days after the sign-in. It is signed with the token key (L4), together with the account's hash. It is **valid** until it expires, while its account exists, is enabled, and has the hash it was signed with. A sign-in starts a **session**: renewing a valid token gives one of the same session, which expires 8 hours later, within the same 7 days.

| A token | |
|---|---|
| Text | The bytes below in base64url, without padding: 87 characters. Numbers are written most significant byte first. |
| Version | 1 byte: `1` |
| Account | The account's id, 16 bytes (W5) |
| Signed in | The time of the sign-in, in seconds since 1970: 8 bytes |
| Expires | In seconds since 1970: 8 bytes |
| Signature | HMAC-SHA256 under the token key, of the bytes above and the account's hash as text: 32 bytes |

**L4.** The **token key** is 256 random bits, which the store keeps with the facts, sealed like a secret (P5). The store makes one where there is none, and a backup holds none (P8), so a server started from a backup has a new one, as does one whose store is opened to end every session. A server given no key makes one at its start.

Sign-in is part of the kernel, as the actions of L1 hash and count too:

| | |
|---|---|
| `Engine.SignInAsync(login, password, address)` | A token and when it expires (L2); or a refusal, with when to try again where a count or the wait refuses it (L5, L6) |
| `Engine.AccountOf(token)`; `Engine.AccountOf(token, out expires)` | The account for which the token is valid now, or null (L3); the second also gives when the token expires, for the Gateway (its G3) |
| `Engine.Renew(token)` | A token of the same session and when it expires, or null where the token is not valid (L3) |
| `Passwords.Hash(password)` | A hash for `Strom.Password` (L1) |
| `Server.SignIn` | Settings: `TokenKey`, which the program that starts the server takes from the store; `TokenLifetime`, 8 hours; `SessionLifetime`, 7 days, or none; `Hashing`, two at a time; and `Recorded`, which is given each record (L7) |
| `SqliteStore.TokenKey`; `OpenAsync(..., endSessions)` | The token key (L4); a new one |

### What follows

- **A session ends** when its account's password is set or changed, even to the same one, as the hash is new; when the account is deleted; when the token key is new; after 8 hours without renewal; and 7 days after its sign-in. Someone who fears that a token of theirs was stolen changes their password, and an administrator ends another account's sessions by setting its password.
- **Disabling an account suspends its sessions.** Its tokens are refused while it is disabled, and are valid again if it is enabled before they expire. It sees nothing meanwhile anyway (A1).
- **A new login ends no session,** as a token names the account.
- **Restoring a backup ends every session,** as the server has a new token key: no token that was revoked after the backup was made is valid again, though the backup brings back the hashes of that time. Everyone signs in again, as clients begin anew anyway (P8).
- **A session outlives restarts of the server,** as the key is in the file. An unattended client, such as a video wall, stays signed in for 7 days without keeping a password.
- **A store opened with `forgetLost`, without the secrets key that sealed the token key,** makes a new one, and every session ends (P6).
- **A copy of the file made otherwise than by `BackupAsync`,** such as a snapshot of the disk, holds the key, and restoring it brings back the sessions that ended since. Its store is opened to end every session.
- **The server keeps no list of sessions.** A token carries what is checked, so nothing is written at a sign-in and nothing is cleaned up. Who is connected is for the Gateway to say.
- **Only the server reads a token.** Clients keep it as they get it, with the time at which it expires. Whoever holds it can read the account's id and the times in it, which help no one to make another.
- **A token is checked in about 2 µs,** with no hash and no disk: 2.0 µs here, of which 0.5 for the HMAC and 0.9 for reading the account.

---

## Limits on attempts

**L5.** Failures to sign in are **counted**. A count with too many failures **refuses** attempts for a while: they are answered at once (`Strom.Throttled`), with no hash, and are not counted. An address is **known** for a login that signed in from it within the last 30 days, and attempts for that login from there count only for the login and the address.

| Count | Refuses | Begins anew |
|---|---|---|
| A login and an address | After 5 failures in a row: for 1 second after the last, and twice as long after each further one, up to 15 minutes | After a success of the login from the address, or 24 hours without a failure |
| An address, over the logins it is not known for | With 20 failures within the last 15 minutes: for 1 second after the last, and twice as long with each further one, up to 15 minutes | As its failures grow older than 15 minutes; a success changes nothing |
| A login, over the addresses not known for it | With 50 failures within the last 15 minutes: for 1 minute after the last | As its failures grow older than 15 minutes |
| An account's wrong current passwords in `Strom.ChangePassword` | As a login and an address do | After a success, or 24 hours without a failure |

An IPv6 address counts by its first 64 bits, and an IPv4 address mapped to IPv6 as IPv4. Counts and known addresses are kept in memory: at most 100 000 counts of each kind, and 20 known addresses for each login, those unused for longest being forgotten first.

**L6.** At most **two passwords are hashed at a time.** The others wait, those of sign-ins from known addresses and of the actions of L1 first. While 100 wait, a sign-in is refused at once (`Strom.Busy`).

### What follows

- **About 100 guesses a day** for one login from one address, 1 800 from one address over many logins, and 4 800 for one login from many addresses, as in Strom 4.
- **An attack does not keep users out of the places they sign in from,** as an address known for a login is refused only for the login and the address. There it keeps out one login at a time, by failing on it. From a new address, or after a restart, users wait until the attack stops.
- **A refused attempt tells nothing,** as no password is checked: a guess made while refused cannot succeed.
- **A success does not take back the failures of an address,** so an attacker cannot undo them by signing in to an account of their own between guesses.
- **Someone holding a stolen session can keep its owner from changing their password,** by failing on it, but not from signing in, which is counted apart. An administrator who sets the password ends that session.
- **A restart forgets every count and every known address.**
- **The server checks 20 to 30 passwords a second,** two at a time: 20 to 29 here. A sign-in waits for its turn at most about 4 seconds, behind 100 others, and one refused as too many wait is told to try again after about that long, reckoned from the hash that the start made (L2).
- **Hashing holds up nothing else:** it is outside the commit lock, and the other cores are free.

---

## Records

**L7.** Each sign-in that is hashed, and the first attempt that each count refuses in each period of refusal, gets a **record** for the audit log: when, from which address, and how it ended: signed in, or refused, and why: no account has the login, it has no password, it is disabled, the password is wrong, or which count refused it. Where an account has the login, the record names the account and its login. It never holds a password, nor a login that no account has.

### What follows

- **The log shows every sign-in and every failure,** but of the attempts that a count refuses only when it began to refuse, so that the log does not grow with an attack.
- **A login that no account has is not recorded,** as people type their password into the login field by mistake.
- **Attempts refused as too many wait are not recorded.** They are for the server's own logs (Hosting).
- **A record is no commit.** Where records of calls are kept, who reads them and for how long is for Audit (Persistence's open question 2).
- **A password set or changed is a commit,** with its record like that of any action (P4), and a refused call of the actions is recorded by the Gateway.

---

## Testing the laws

Sign-in is tested against the statements, like the kernel, in `Strom.Tests`, and the token key with the store, in `Strom.Sqlite.Tests`:

| Test | Checks |
|---|---|
| Passwords are set with both actions and by the server, the same one twice, and the world, the file and the log are searched. | `Strom.Password` holds a hash of the form above and never the password, with a new salt each time, and the log has `true` where it changed (L1) |
| An account writes `Strom.Password`, one sets the password of an account that can do more, and an owner gives a wrong current password. | Each is refused, and the wrong password is counted (L1) |
| New passwords of 14, 15, 1024 and 1025 characters, of characters outside the Basic Multilingual Plane too. | Those of 14 and of 1025 code points are refused (L1) |
| Sign-ins with the right password, with capitals in the login, with a wrong password, with a login that no account has, to a disabled account, to one without a password, with a login that two accounts have, and with white space around the login. | The first two get tokens, and the others the same refusal, after a hash each (L2) |
| Values of `Strom.Password` that are not hashes of the form: a password, and hashes of 0 and -1 iterations, of text that is not base64, and of another method. | None signs in (L1) |
| The same attempts, 20 times each, timed. | The medians of the kinds are within 10 % of each other (L2) |
| Tokens are checked as they are, after 8 hours, after renewals for 7 days, after a password is set, changed, and changed to the same one, after a delete, a disable and enabling again, after a restart, a restored backup, a lost key and a store opened to end every session, and with one byte changed. | Each is valid or not as L3 and L4 say |
| Failures under each count, from IPv6 addresses too, with a clock that the test moves, and more counts and known addresses than are kept. | Refusals begin, double, stop and begin anew as the table of L5 says; addresses known for a login are refused only for the login and the address; a refused attempt is answered at once, without a hash, and is not counted; an IPv6 address counts by its first 64 bits, and a mapped IPv4 address as IPv4; what was unused for longest is forgotten first |
| Wrong current passwords are given to `Strom.ChangePassword` again and again. | Its count refuses them, and sign-in goes on (L5) |
| 300 sign-ins at once, from known and unknown addresses. | At most two are hashed at a time, known addresses first, and while 100 wait the next is refused at once (L6) |
| Attempts of every kind, and a count that refuses many. | A record for each that is hashed and for the first refused in each period, with a login only where an account has it, and no password in any (L7) |
| A hash, a sign-in and a check of a token are timed. | They take at most three times what this document states |
| Statements are taken out of sign-in, one at a time. | At least one test fails for each, but for those that guard against what no test here brings about |

Of 104 statements taken out of sign-in or changed, one at a time, the store's for the token key among them, each made at least one test fail but three, which guard against what no test here brings about: a comparison of hashes whose time would tell how much of one matched; the token key in a journal that SQLite would write on the disk while it deletes the key from a backup; and another value sealed without a binding, which could then open as the token key.

---

## Decisions

All are confirmed. Those that keep what Strom 4 decided say so.

| Decision | Why | What it costs, and what changing it takes |
|---|---|---|
| **PBKDF2 with HMAC-SHA256 and 600 000 iterations,** which OWASP recommends where PBKDF2 is used. Strom 4 used ASP.NET Core's `PasswordHasher`: 100 000 iterations with HMAC-SHA512. | .NET has it without a package. NIST permits it, and it has implementations validated under FIPS 140, which some customers require. | About 70 ms of a processor for each hash. A stolen hash is cheaper to guess on graphics processors than one of Argon2id, which OWASP recommends first and .NET does not have: a package could bring it, as a hash names its method. |
| **Only the server writes `Strom.Password`,** through two actions. | The server makes a hash from the password: one made by a client would be a password itself. A3 already binds actions that act as the server, so whoever sets a password still needs all that the account can do. | A client sets a password with an action, not as it writes other properties. |
| **15 to 1024 characters,** without rules about the kinds of characters, and without expiry. Strom 4 asked for 12, a setting. | NIST SP 800-63B-4 requires 15 where a password is the only factor, as it is here, counts code points, and forbids rules of kinds and expiry. | Longer passwords to type. A setting could lower the minimum, and adding one later breaks nothing. |
| **No credential stamp:** a token is signed together with the account's hash. Strom 4 kept a stamp beside the hash, and changed it when a password was set or changed, when a user was disabled or deleted, and with `endSessions`. | A password set or changed ends the sessions, with nothing more to write or to keep. | There is no `endSessions`: one ends one's sessions by changing one's password, to the same one if one likes, and another account's by setting its password. |
| **Disabling an account suspends its sessions** rather than ending them. | A write of `Strom.Enabled` does nothing but write it, like every write in the core. Ending sessions for good would need a fact that every disabling writes too, which every client would have to know of. | An account enabled again within 8 hours has its sessions back, so whoever disables an account because a token was stolen sets its password too. |
| **Tokens of 8 hours, renewed within sessions of 7 days,** as in Strom 4. Both are settings. | An unattended client stays connected for days without keeping a password, and a stolen token lives 8 hours unless it is renewed, and never beyond its session. | Clients renew their tokens while connected (Gateway). |
| **The token key is kept with the facts, but not in backups.** Strom 4 kept it outside the database, and replaced it by hand when a backup was restored. | A restored backup ends every session by itself, with no step to forget, and there is no key to keep beside the secrets keys. Sessions outlive restarts. | Persistence keeps one value more, and leaves it out of backups. A copy made otherwise holds it (L4). Keeping the key outside again brings back the step at a restore. |
| **Throttling as in Strom 4,** with its numbers fixed rather than settings, and `Strom.ChangePassword` counted for the account alone. | Guessing is slowed from one place and from many, and an attack does not keep users out of the addresses they know. | A restart forgets the counts. A stolen session can keep its owner from changing their password for a while (L5). |
| **Each sign-in that is hashed is recorded,** and the first attempt that a count refuses in each period, as in Strom 4. | The log shows who signed in from where, and who tried, without growing with an attack. | The other refused attempts are only in the server's own logs. |

---

## Open questions

1. **A second factor,** such as one-time codes or security keys, which Strom 4 did not have either. Where there is one, NIST asks for at least 8 characters rather than 15.
2. **A list of passwords that are refused,** as NIST asks: common ones, and those known from breaches. Strom 4 had none. It would need a list that is kept up to date, or a service that is asked.
3. **Accounts of another system,** such as Active Directory or OpenID Connect, which Strom 4 did not have either: whether an account could sign in without a password, on that system's word.

---

## Not in this document

| What | Where |
|---|---|
| How a client sends its login and password and gets its token, over HTTPS only; how a connection gives its token, renews it, and is closed once it is not valid; whether a connection that changed its password goes on, signed in again with the new one | Gateway |
| The client's address: that of the connection, or, behind proxies that the server trusts, from `X-Forwarded-For`; and that tokens in the query string are never logged | Gateway |
| Where records are kept, who reads them, and for how long | Audit |
| Where the secrets keys are kept, which seal the token key; setting up the first administrator, and a tool that recovers a forgotten password | Hosting |

---

## Where Strom 4's sign-in went

| Strom 4 | Strom 5 |
|---|---|
| `Credentials`: a hash made by ASP.NET Core's `PasswordHasher`, and a credential stamp, never returned | `Strom.Password` holds a hash of its own form (L1), sealed on disk (P5); there is no stamp (L3) |
| `SetPassword` of users and of superadmins, which needs `UserManagement` and holding the user's access | `Strom.SetPassword`, which needs `ManageAccounts`; A3 asks for the rest (L1) |
| `changePassword`, an operation of the gateway, which gave its connection a new token | `Strom.ChangePassword`, an action (L1); whether its connection goes on is the Gateway's |
| `IEngineScope.SetPasswordAsync`, for installation and recovery tools | The server writes a hash made with `Passwords.Hash` (L1) |
| `SetLogin`, `SetEnabled` | Writes of `Strom.Login` and `Strom.Enabled`, which A3 binds (core) |
| At least 12 characters (a setting) and at most 1024, with no kinds and no expiry | 15 to 1024 code points, with no kinds and no expiry (L1) |
| Logins unique without regard to capitals, in form C and without white space around them; `POST /login` made the given one so | Logins unique and without capitals (core); sign-in makes the given one small, and changes nothing else (L2) |
| The same answer, after a hash, for an unknown login, a wrong password, a user without a password and a disabled one | The same (L2) |
| Tokens signed with HMAC-SHA256, naming the user, the stamp and the time of sign-in; 8 hours, and sessions of 7 days | The same, signed together with the account's hash in place of a stamp (L3) |
| `renewToken` | Renewing (L3), on a connection (Gateway) |
| `endSessions` | Changing one's password, to the same one if one likes (L3) |
| Disabling or deleting a user revokes their tokens | Deleting ends the sessions, and disabling suspends them (L3) |
| A signing key made at installation and kept outside the database, replaced by hand when a backup is restored | The token key, kept with the facts but in no backup (L4) |
| Failures counted under three keys, with known addresses; `changePassword` under keys of its own | The same counts (L5), with `Strom.ChangePassword` counted for the account alone |
| Throttling numbers that are settings | Fixed (L5) |
| At most 2 hashes at a time, those from known addresses first; 503 when 100 wait | The same (L6); how a refusal is answered is the Gateway's |
| The client's address from `X-Forwarded-For` behind trusted proxies; IPv6 by its first 64 bits | Counting by 64 bits (L5); finding the address is the Gateway's |
| Audit records `Strom.Audit.Login`, `ChangePassword` and `EndSessions`, with the login where an account has it, and the address; the first attempt refused under a key in each period | Records of sign-ins (L7); a password set or changed is a commit with its record (P4), and a refused call is recorded by the Gateway |
| A superadmin without a password does not count as one who can sign in | A4 (core) |
| Tokens in the query string are never logged | Gateway |
