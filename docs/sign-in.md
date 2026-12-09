# Sign-in with Microsoft Entra ID: plan and check

- **Status:** Draft, a plan to be proved by a check in the skeleton step
- **Date:** 2026-12-09
- **Related:** the [design](design.md) (order of work) and the [build journal](building-on-eolent.md)

## 1. Direction

People sign in to Branchyard with **Microsoft Entra ID**, as the **only** token issuer. Eolent accepts tokens of one configured issuer per deployment and supports any OpenID Connect provider that issues JWTs, so no code and no extra service is planned. Google accounts, if they must sign in, are invited to the Entra tenant as **guest users** (Entra's Google federation for guests); their tokens are then still Entra's.

This is a direction, not yet a fact: nothing in Eolent's own documents or tests has been run against Entra. The check in section 4 proves it. If the check fails on a point that cannot be configured away, the fallback of section 6 applies.

## 2. What Eolent gives

| Need | Eolent |
|---|---|
| Accept tokens of one issuer | The issuer and the audience are configuration (`Authentication:Authority`, `Authentication:Audience`) |
| Bind a person to a user | By the pair (issuer, subject); an invitation of the person's **verified** e-mail address, or, when switched on, a new user with no role on the first sign-in (`Identity:AutoProvision`). Automatic creation must never attach a sign-in to an existing invited user through an e-mail that is not verified; check 3 proves it |
| Claim names | Renamable by configuration (`Identity:Claims:*`), for an issuer that cannot write the defaults |
| Roles | Assigned inside the application (viewer, tester, admin); mapping from groups is optional and later |
| One tenant | Single-tenant mode needs no `tenant_id` claim |
| The browser | The web project signs in with its own OpenID Connect client (authorization code with PKCE, no secret) |

## 3. Setup in Entra (done by someone who administers the Entra tenant)

1. **An API registration** (single tenant): an application ID URI, one exposed scope (for example `access_as_user`), and `accessTokenAcceptedVersion` set to `2` in its manifest, so tokens are version 2.
2. **A single-page application registration** (or the platform "single-page application" of the same registration): redirect addresses of the web project over HTTPS, authorization code with PKCE, **no client secret**, the permission to the API's scope with administrator consent.
3. **Optional claims** on the access token: `email`, and `xms_edov` ("the e-mail's domain owner is verified"), so Eolent can see an address and whether it is verified (check 3).
4. **Assignment required** on the enterprise application, with the testers, developers and administrators (a group) assigned, so Entra decides who may get a token at all.
5. **For Google users:** the Google guest federation turned on in the tenant, and the Google users invited as guests (check 6).

The values to give back: the tenant id, the API's client id and application ID URI, the scope name, and the web project's client id.

## 4. The check

Run when the application skeleton exists and runs, against a real Entra tenant. Each row has an expected result; the outcome of each goes into the [build journal](building-on-eolent.md), and each gap becomes an issue on the Eolent repositories.

| # | What | Expected |
|---|---|---|
| 1 | The web project signs in and gets a token | A JWT: `iss` is the tenant's version 2 issuer, `aud` is the API's client id, the scope is present |
| 2 | The API verifies it | `GET /api/v1/me/access` answers `200`; a token for another audience, another issuer, a token that expired, or a token of another tenant of Entra answers `401` |
| 3 | A person is bound by an invited e-mail | An invited person's first sign-in binds (issuer, subject) to the invited user. Needs `email` in the token and a way to see it is verified: either `xms_edov` is mapped as the verified claim, or the deployment turns on automatic creation of a user with no role and an administrator then assigns roles. With automatic creation, a person whose e-mail is **not** verified must get a separate user with no role and must not take over an invited user's place. **The way chosen is written down** |
| 4 | Roles | Viewer cannot create, tester can create and change their own environments, administrator can do everything (once the modules exist; before that, the identity module's own checks) |
| 5 | Groups (optional) | If groups are mapped later: a person in many groups (more than Entra puts in a token) is handled, and the result is written down. Not needed for v1 |
| 6 | A Google guest | A Google account invited as a guest signs in; its token has the tenant's issuer, a stable subject and an e-mail. If this is not possible, Google users are out of v1 or the fallback applies |
| 7 | Renewal and removal | The session renews without a new sign-in; a person removed from the assignment in Entra gets no new token, and the application refuses them when the old token expires |
| 8 | No secret in the browser or the repository | The web project has no client secret and nothing of the tenant's credentials is in a repository |

## 5. Who does what

| Who | What |
|---|---|
| Entra administrator | Sections 3.1–3.5; gives back the values of section 3 |
| The build (Claude and the maintainer) | Configures Branchyard with them, runs the check, writes the results and the gaps |
| The maintainer | Decides the way chosen in check 3, and what happens to Google users if check 6 fails |

## 6. Fallback

If the check shows that Entra alone cannot work (for example the verified e-mail cannot be established by configuration, or Google users cannot be admitted), Branchyard uses an **identity broker** that federates Entra and Google and issues the tokens itself. The candidate is a production ZITADEL as one more stack on the same server, set up from its own production documentation (not from Eolent's reference kit, which is for local use only). The application's configuration stays the same shape: only the issuer, the audience and the claim names change.

## 7. Where it fits

The check runs in the **skeleton step** of the [design](design.md)'s order of work: when the application exists and runs, and before any later step depends on roles. Nothing in the requirements documents depends on which issuer is used.
