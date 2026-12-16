// The frontend module of Sources: its routes, menu entries and texts.
import type { ComponentType } from "react";
import type { ModuleRegistration } from "@eolent/core";
import { CodeHostsPage } from "./codehosts.tsx";
import { codeHostMessages } from "./codehosts.messages.ts";
import { PullRequestsPage } from "./pullrequests.tsx";
import { pullRequestMessages } from "./pullrequests.messages.ts";

/** Register it with `registry.register(sourcesModule())` and `catalog.register("sources", sourcesMessages)` (src/modules/index.ts does). */
export function sourcesModule(): ModuleRegistration<ComponentType> {
  return {
    name: "Sources",
    routes: [
      { id: "sources.pullRequests", path: "/pull-requests", component: PullRequestsPage, permission: "Sources.PullRequests.Read" },
      { id: "sources.pullRequests.record", path: "/pull-requests/:id", component: PullRequestsPage, permission: "Sources.PullRequests.Read" },
      { id: "sources.codeHosts", path: "/code-hosts", component: CodeHostsPage, permission: "Sources.CodeHosts.Read" },
      { id: "sources.codeHosts.record", path: "/code-hosts/:id", component: CodeHostsPage, permission: "Sources.CodeHosts.Read" },
      // eolent:routes
    ],
    menu: [
      { id: "sources.menu.pullRequests", label: "sources.pullRequests.menu", route: "sources.pullRequests", permission: "Sources.PullRequests.Read" },
      { id: "sources.menu.codeHosts", label: "sources.codeHosts.menu", route: "sources.codeHosts", permission: "Sources.CodeHosts.Read" },
      // eolent:menu
    ],
    create: [
      { id: "sources.create.codeHost", label: "sources.codeHosts.create", route: "sources.codeHosts", permission: "Sources.CodeHosts.Create" },
      // eolent:create
    ],
  };
}

export const sourcesMessages = {
  en: {
    ...pullRequestMessages.en,
    ...codeHostMessages.en,
    // eolent:messages-en
  },
  cs: {
    ...pullRequestMessages.cs,
    ...codeHostMessages.cs,
    // eolent:messages-cs
  },
};
