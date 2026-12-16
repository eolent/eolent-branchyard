# Start a branch on Branchyard

How to run a branch, a pull request or the default branch of your repositories as an environment of its own, with its
own addresses. This assumes an administrator has set Branchyard up: a source (your code host), the followed projects
and a published template. If **New environment** says that no template has a published version, ask them first.

## 1. Find what you want to run

- **A pull request:** open **Pull requests**. It lists the open pull requests of the followed projects; search by title,
  branch name or author. **Refresh now** reads the code host again if yours is missing.
- **A branch without a pull request:** you only need its name.
- **The default branch:** nothing to look up.

## 2. Create the environment

1. Open **Environments** and choose **New environment**.
2. **Name:** a short name that says what runs, for example `invoice-fix` or `main`. It must be unique among the
   environments that are not destroyed.
3. **Template version:** the stack to run. A template lists every part of the stack (database, back end, front end,
   workers) and the repositories they are built from.
4. **Host name:** leave **The first free host name**, or pick one. A template has a small pool of host names; when they
   are all taken, destroy an environment you no longer need.
5. **Branch of each component:** every part that is built from a repository gets a choice:
   - **Default branch (…)**: the repository's default branch;
   - an open **pull request** of that repository: its source branch;
   - **A branch by name**: type it.

   Components of different repositories can run different branches, for example a back-end pull request with the
   front end's default branch.
6. Choose **Deploy**. The deployment is queued and starts within a minute.

Branchyard resolves every choice to a commit when you deploy; the environment's **Branches and commits** shows which.

## 3. Wait for it, then open it

The environment goes through **Queued**, **Building** and **Succeeded** (or **Failed**, with a note that says which
step failed). The first deployment of a stack takes longest, because every image is built from scratch.

When it succeeded, **Addresses** lists the links, for example `https://web-<host name>.<domain>`. Sign in as usual. If
sign-in refuses the address, the host name is not registered at your identity provider yet: ask an administrator.

Each environment has its own database, created empty and filled by the stack's migrations and seed steps. Its data is
gone when the environment is destroyed.

## 4. Deploy new commits

Pushed to the branch? Deploy the environment again to run the new head. This is in the API for now:
`POST /api/v1/environments/{id}/redeploy` with the header `If-Match` set to the environment's current `ETag` (from
`GET /api/v1/environments/{id}`, or the last answer that changed it). An empty body (`{}`) keeps every branch and takes
its newest commit; list a component in `components` to switch it to another branch or pull request. The database stays:
only the new migrations run.

## 5. Keep it as long as you need it

An environment has an expiry, shown as **Stops on**. Then it is stopped with its data kept, and destroyed if nobody starts
it again within the grace period. **Extend** adds workdays, up to the longest life.

For one that has to run for a whole project, an administrator opens it, writes the reason and chooses **Keep running**. It
then has no expiry until **Let it expire again** is chosen. It still takes one of the places for running environments, so
others may have to wait for one.

## 6. Destroy it when you are done

Open the environment and choose **Destroy**. Its containers, its stack and its clones are removed and its host name is
free again. This cannot be undone.

## The same through the API

Everything above is also in the API (see the description at `/openapi`), with a token of a person who may create
environments:

```http
POST /api/v1/environments
Content-Type: application/json
Idempotency-Key: <a new value per request>

{
  "name": "invoice-fix",
  "templateVersionId": "<a published version>",
  "hostName": null,
  "components": [
    { "component": "api", "pullRequestId": "<from GET /api/v1/pull-requests>", "branch": null },
    { "component": "web", "pullRequestId": null, "branch": "feature/new-form" }
  ]
}
```

```http
GET /api/v1/environments/<id>                      -> ETag: "<tag>"

POST /api/v1/environments/<id>/redeploy
If-Match: "<tag>"
Content-Type: application/json

{ "components": [ { "component": "api", "pullRequestId": null, "branch": "feature/other" } ] }

POST /api/v1/environments/<id>/destroy
If-Match: "<tag>"
```

On create, a component that is not listed runs its repository's default branch, so `"components": []` runs the default branch
everywhere. `GET /api/v1/environment-options` lists the published versions, their components and the free host names;
`GET /api/v1/environments/{id}/deployments` shows how a deployment is doing.
