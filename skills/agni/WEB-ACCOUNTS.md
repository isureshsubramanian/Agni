# Accounts of a web program

Who may sign in, how, and what a manager can do. Routes, settings and everything else about web programs are in [WEB.md](WEB.md).

## Sign in: the accounts line

One line gives a program its login: accounts, passwords, codes from a phone, invitations and roles. It stands at the top level of a file, at the start of a line, at most once in a program with `[web]` (`AGNI3990` to `AGNI3992`). The framework answers the addresses below `/account`; the program writes its own routes and one function that sends messages.

```agni
choice Role {
    Member
    Manager
}

choice MailError {
    NotSent(problem: CallError) status 503 "Not sent"
}

record Mail {
    to: Email
    subject: Text
    text: Secret
}

record ClubSettings {
    mail_key: Secret
}

accounts access Manager sign_up invited

// Sends the invitations, codes and warnings of the accounts.
on account_message
async fn send_mail(message: AccountMessage, settings: ClubSettings) -> Result<Nothing, MailError> {
    let mail = Mail(to: message.to, subject: message.subject, text: message.text)
    let sent: Result<Nothing, CallError> = await web_post(web"https://mail.example.com/send", mail, bearer: settings.mail_key)
    match sent {
        Ok() => return Ok()
        Err(problem) => return Err(NotSent(problem: problem))
    }
}

// Says who is asking.
get "/me" access signed_in
fn me(user: User) -> Text {
    return "{user.id} {user.email} {user.has(Manager)}"
}

async fn main() {
    let settings: ClubSettings = read_settings().unwrap()
    match await open_database() {
        Ok(db) => await serve(db, settings)
        Err(problem) => print(problem.message)
    }
}
```

```toml
name = "club"

[web]
calls = "https://mail.example.com"

[database]
kind = "sqlite"
```

- `Manager` is a role of the choice the route lines use (`AGNI3993`); people with it invite people and give roles. `sign_up invited` lets in only invited people; `sign_up open` lets everybody make an account. `needs device` is not available yet (`AGNI3996`).
- Every route or `static` line for `signed_in`, a role or a key needs the accounts line (`AGNI3994`), the accounts line needs the message function (`AGNI3998`), and `serve` is given the `Database` (`AGNI3995`).

### From nothing to the first person signed in

1. **Make the login tables.** Set up the database as in [DATABASE.md](DATABASE.md). `agni web tables main.agni` prints their script for the database kind in `agni.toml` and changes nothing. The owner of the database runs it once. Without the tables the server does not start and says so.
2. **Set the settings:** `DATABASE_URL`, and `WEB_ACCOUNTS_KEY` with 64 hex letters from `openssl rand -hex 32`, the same at every start; also the program's own settings, here `MAIL_KEY`. `agni web check main.agni` tests them all and the tables. A missing or wrong key, or another key than the one this database was used with, stops the start with one line.
3. **Make a code for the first manager:** `agni web first-account main.agni --email boss@example.com`. The code is valid for 30 minutes and shown only there. Once a manager exists the command is refused, and so is every such code made earlier; a person who accepted a code and never signed in counts as manager only until that code ends.
4. **Start the server** with `agni run main.agni` and accept the code with a new password:

   ```sh
   curl -b jar -c jar -H "Sec-Fetch-Site: same-origin" --json '{"code": "THE CODE", "password": "a long password"}' http://localhost:8080/account/invitation/accept
   ```

   The answer is shown once: `phone_secret`, which the person types as the key into an authenticator app on the phone (time-based, 6 digits), and `recovery_codes`, which they keep in a safe place. When the answer got lost, send the same code with the same password again: until the first complete sign-in, and within the time of the code, each time gives fresh secrets and the earlier ones no longer work.
5. **Sign in** in two steps, first the password, then the number the phone shows (or a recovery code, each once):

   ```sh
   curl -b jar -c jar -H "Sec-Fetch-Site: same-origin" --json '{"email": "boss@example.com", "password": "a long password"}' http://localhost:8080/account/sign-in
   curl -b jar -c jar -H "Sec-Fetch-Site: same-origin" --json '{"code": "123456"}' http://localhost:8080/account/sign-in/code
   curl -b jar http://localhost:8080/me
   ```

6. **Invite the others:** the manager posts `{"email": "ann@example.com", "role": "Member"}` to `/account/people/invite`. The message function sends Ann a code, and Ann goes on at step 4.

A browser keeps the cookie and sends `Sec-Fetch-Site` itself; other programs send that header with every `POST`.

### The person asking

- One value says who is asking. The server makes it once per request from the session and gives it to the access check, to `$owner` and to the function. A route function may ask for `user: User`: `user.id` (the same number the `owned` columns hold), `user.email` and `user.has(Staff)`, with a role written directly (`AGNI3940`). `User` is refused on a route open to `public` or to a key (`AGNI3997`). Only the login makes a `User` or an `AccountMessage`; outside a test the program never does (`AGNI3950`).
- Not signed in is 401 `no-login`; signed in with the wrong role is 403 `not-allowed`; `needs fresh` wants a sign-in or `/account/prove-again` in the last 5 minutes, else 403 `needs-fresh-proof`. Never a redirect.
- Roles are stored by case name. A stored name the program no longer has gives no right. A changed role works from the next request; a running request keeps the roles it started with.
- Signing out, signing out everywhere, a password change or reset (for the other sessions), closing an account and ending its sessions also end the requests running for those sessions: they answer 401.
- `db` in a route records the person's number in the record of changes (`changed_by`); for a program with a key it is the owner's number and the key's, `7 key 3f0c...`.
- `user.email` and `message.to` are [personal fields](WEB.md#personal-fields): `log` refuses them, and `"{user}"` shows `(personal)`. Log `user.id`.

### The message function

`on account_message` stands directly above one async function (`AGNI3999`) that takes `message: AccountMessage` and, by type, the `Database` and the settings record, and gives `Result<Nothing, E>`. Without it a program with an accounts line does not compile (`AGNI3998`). `AccountMessage` has `kind` (`"invitation"`, `"reset"`, `"phone"` or `"warning"`), `to: Email`, `subject: Text` and `text: Secret`. The text holds the code, so the program cannot print, log or answer with it, or make a `Text` of it; it goes on in a `Secret` field of the body of `web_post`, as in the example. Messages are sent in the background, after the answer: an `Err` or a stop is logged as `account message not sent` with the kind only, never the code or the address, and the visitor's answer does not change. With SQLite, let the function send the message and write nothing to the database: only known people get a reset message, so a write there can be measured by a stranger.

### While somebody guesses passwords

Wrong tries never switch a password off and never send the person a message. The second proof is always needed. Each network has 5 tries at one account, then waits that grow to 15 minutes. After 50 tries at one account from all networks, until one hour passes without a try:

- A browser that signed in to this account before goes on as usual. A sign-in with both proofs gives it the cookie `__Host-known` for 180 days; it holds no personal data and is no proof. It has its own 5 tries with growing waits. A new password, a reset, signing out everywhere, a new phone, a restarted phone, closing the account and a manager ending the sessions end it; that browser then gets a puzzle like any other.
- Every other browser gets a puzzle, also for an address that has no account. The person clicks nothing and waits about 1 to 2 seconds, a slow phone a few more. Nothing goes to another service.

A page loads the script of the framework and calls one function, which solves the puzzle when asked:

```html
<script src="/account/puzzle.js" defer></script>
```

```js
const answer = await agniSignIn(email, password);
```

`answer` is the `Response` of `POST /account/sign-in`: 200 leads to the code step, 401, 429 and 503 (`busy`, try again) are shown to the person. The script works under the content rules of `static` files, and computes in a worker so that the page stays usable.

**Without the script** (a program, a page of your own): send `email` and `password` as always. The refusal is status 403 and holds the puzzle:

```json
{"type": "about:blank#needs-puzzle", "title": "Please solve the puzzle and send this again", "status": 403, "number": "...", "problems": [], "puzzle": {"text": "0000019B...", "bits": 15, "parts": 16, "seconds": 120}}
```

1. For every part `p` from 0 to `parts` - 1, find a whole number `n` (try 0, 1, 2, ...) for which the SHA-256 of the ASCII text `text` + `.` + `p` + `.` + `n` starts with `bits` zero bits. `text` is taken letter by letter as it came; `p` and `n` are written in decimal digits.
2. Join the numbers in the order of the parts with `-`, such as `81234-502-...`.
3. Send the same request again within `seconds`, with two more fields: `"puzzle"` (the `text`) and `"solution"` (the joined numbers).

A solution works once and only for that address. When it is wrong, late or used, the answer is a new puzzle.

### Addresses below `/account`

The `POST` addresses take JSON or a form (`application/x-www-form-urlencoded`), give JSON, and refuse other content types (415) and unknown fields (400). A `POST` needs `Sec-Fetch-Site: same-origin` or the site's own `Origin`, else 403 `cross-site`. Known and unknown people get the same answer in the same time: the steps that may send a message answer 202 at once and do the work in the background.

| Address | Who | Sends | Answer |
|---|---|---|---|
| `POST /account/sign-in` | everybody | `email`, `password`; after a [puzzle](#while-somebody-guesses-passwords) also `puzzle`, `solution` | 200 `{"next": "code"}` and a step cookie; else 401 `sign-in-refused` or 403 `needs-puzzle` |
| `GET /account/puzzle.js` | everybody | nothing | the script with `agniSignIn` |
| `POST /account/sign-in/code` | everybody with the step cookie | `code`: phone code or recovery code | 200 `{"next": "done"}` and the session cookie; else 401 `sign-in-refused` |
| `POST /account/sign-out` | signed in | nothing | 204 |
| `POST /account/sign-out-everywhere` | signed in | nothing | 204, every session of the person ends |
| `GET /account/me` | signed in | nothing | 200 `{"id", "email", "roles"}` |
| `POST /account/password` | signed in | `password`, `new_password` | 204; the other sessions end |
| `POST /account/reset/start` | everybody | `email` | 202 `{"sent": "if-known"}`; a known person gets a reset code |
| `POST /account/reset/finish` | everybody | `code`, `password` | 204, every session ends; else 400 `code-refused` |
| `POST /account/phone/start` | signed in, fresh | `password`, `code` | 200 `{"phone_secret"}` |
| `POST /account/phone/finish` | signed in | `code` from the new phone | 204; else 400 `code-refused` |
| `POST /account/phone/restart` | everybody | `code` from the message, `password` | 200 `{"phone_secret", "recovery_codes"}`; else 400 `code-refused` |
| `POST /account/recovery-codes` | signed in, fresh | `password`, `code` | 200 `{"recovery_codes": [...]}`; the old ones end |
| `POST /account/invitation/accept` | everybody | `code`, `password` | 200 `{"phone_secret", "recovery_codes"}`, again with the same password until the first sign-in; else 400 `code-refused` |
| `POST /account/sign-up` | everybody, only with `sign_up open` | `email` | 202 `{"sent": "if-new"}`; a new address gets an invitation, a known one a warning |
| `POST /account/prove-again` | signed in | `password`, `code` | 204 and a new session cookie that counts as fresh |
| `GET /account/people?after=N` | `Manager`, fresh | nothing | 200 `{"people": [{"id", "email", "invited", "closed", "roles"}], "next"}`, 50 a page |
| `POST /account/people/invite` | `Manager`, fresh | `email`, `role` (may be left out) | 202 `{"sent": "if-new"}` |
| `POST /account/people/give-role` | `Manager`, fresh | `person`, `role` | 204; 404 `no-person` |
| `POST /account/people/take-role` | `Manager`, fresh | `person`, `role` | 204; 409 `last-manager` for the last manager |
| `POST /account/people/close` | `Manager`, fresh | `person` | 204, its sessions end; 409 `last-manager` |
| `POST /account/people/reopen` | `Manager`, fresh | `person` | 204 |
| `POST /account/people/end-sessions` | `Manager`, fresh | `person` | 204 |
| `POST /account/people/restart-phone` | `Manager`, fresh | `person`, `person_checked` (may be left out) | 204; 404 `no-person`, 409 `own-account`, 409 `password-by-mail`; see [a lost phone](#someone-lost-their-phone) |
| `GET /account/keys?after=NUMBER` | `Manager`, fresh | nothing | 200 `{"keys": [{"number", "name", "person", "rights", "made", "ends"}], "next"}`, 50 a page |
| `POST /account/keys/make` | `Manager`, fresh | `person`, `name`, `rights`, `days` | 201, the same fields and `key`, shown only here; 404 `no-person`; 409 `too-many-keys` |
| `POST /account/keys/cancel` | `Manager`, fresh | `number` | 204; 404 `no-key` |

- All servers of one program need the right time, at most about 30 seconds apart; a server with a wrong clock refuses correct phone numbers.
- Every sign-in needs the second proof. An invitation works within 72 hours and ends with the first sign-in, a reset code or phone code works once within 10 minutes. `invited` in the list of people is true until the first sign-in. A person who forgot the password before it needs a new invitation; one who already has a role gets it only from a manager. Managers together can send one address 3 invitations in 10 minutes, sign-ups up to 3 more; further ones are dropped without a message. Too many tries give 429 with `Retry-After`.
- A wrong `role` or `person` is 400 naming the field. A password has at least 8 letters and is not one of the 100,000 most common ones, in capitals or small letters; it is checked before the code, so a refused password uses up neither the code nor a try.

### Someone lost their phone

A recovery code signs in, and `/account/phone/start` sets up the new phone. Without phone and recovery codes a manager helps:

1. The manager speaks with the person and posts `{"person": 7}` to `/account/people/restart-phone`. At once every session and running request of the person ends, and the old phone and all recovery codes stop working. The person gets a warning and a message of kind `phone` with a code; the manager never sees the code. At most 3 restarts in 10 minutes.
2. The person posts that code **and their password** to `/account/phone/restart` within 10 minutes, gets a new `phone_secret` and new `recovery_codes`, and signs in with the first number of the new phone.

- **Password forgotten too:** first the password, then the phone. The person chooses a new password with a reset code; that ends an open phone code. The next restart is refused with 409 `password-by-mail`, because such a password shows only that somebody reads the mailbox. The manager makes sure it is really the person, in person or by a call to a known number, and sends `"person_checked": "yes"` as well.
- **The last manager** cannot ask anybody. Whoever runs the server calls `agni web restart-phone main.agni --email boss@example.com`. It prints a code, valid for 30 minutes, for step 2, and is refused while another manager can sign in. It does not say whether the password came by mail, so make sure first that it is really this person. It sends no message; the person gets a warning when the new phone is set up.
- The database keeps who did the latest restart and when: in `agni_person_roles` the person has the row `#phone-restart-by-3`, with the number of the manager, or `#phone-restart-by-server`.

## Keys for programs

Another server, a script or a phone calls the service with a key instead of signing in. The route line names the right the key needs: `key` and a case of a choice that is not the choice of the roles.

```agni
choice Program {
    StockFeed
    PriceFeed
}

choice Role {
    Manager
}

choice MailError {
    NotSent status 503 "The message was not sent"
}

accounts access Manager sign_up invited

// Sends an account message; see the message function above.
on account_message
async fn send_message(message: AccountMessage) -> Result<Nothing, MailError> {
    return Err(NotSent)
}

// Tells how many pieces are in stock.
get "/stock/{id}" access key StockFeed
fn stock_of(id: Int) -> Int {
    return id
}
```

A person with the manager role makes the key, so the program needs the [accounts line](#sign-in-the-accounts-line) (`AGNI3994`); `main` is written as there. `person` is the number of the owner, `rights` one or more cases with commas between them, `days` the life:

```sh
curl -b jar -H "Sec-Fetch-Site: same-origin" --json '{"person": 7, "name": "Warehouse", "rights": "StockFeed", "days": 90}' http://localhost:8080/account/keys/make
```

The answer holds `key`, 64 hex letters, this one time; the database keeps only a hash of it. The other program keeps it as a secret and sends it in one header, and nowhere else; in Agni that is `await web_get(address, bearer: settings.stock_key)`:

```sh
curl -H "Authorization: Bearer $STOCK_KEY" https://shop.example.com/stock/4
```

- A key opens only the routes that name one of its rights, and public ones. Every other route, also below `/account`, answers 401; a route for another key answers 403 `not-allowed`. The rights of its owner never count.
- An unknown, cancelled or ended key, and one whose owner's account was closed, answers the same 401 `no-login` from the next request on, on every server. Closing the account cancels its keys for good.
- A key lives at most 365 days, and a person owns at most 10 at once. The owner gets a `"warning"` message when one is made or cancelled.
- A key in an address, a form or a cookie does not count. When a request has the header, its cookies do not count. No `Sec-Fetch-Site` is needed with a key.
- After 20 wrong keys from one network the next wrong ones get 429 with `Retry-After`; a right key still works. Only 50 requests with a key are looked up at the same time from one network; more get 429. The log names a key as `key` and its `number`, never the key.
