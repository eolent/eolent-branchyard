// The frontend module of Sources: its routes, menu entries and texts.
import type { ComponentType } from "react";
import type { ModuleRegistration } from "@eolent/core";
import { PullRequestsPage } from "./pullrequests.tsx";
import { pullRequestMessages } from "./pullrequests.messages.ts";

/** Register it with `registry.register(sourcesModule())` and `catalog.register("sources", sourcesMessages)` (src/modules/index.ts does). */
export function sourcesModule(): ModuleRegistration<ComponentType> {
  return {
    name: "Sources",
    routes: [
      { id: "sources.pullRequests", path: "/pull-requests", component: PullRequestsPage, permission: "Sources.PullRequests.Read" },
      { id: "sources.pullRequests.record", path: "/pull-requests/:id", component: PullRequestsPage, permission: "Sources.PullRequests.Read" },
      // eolent:routes
    ],
    menu: [
      { id: "sources.menu.pullRequests", label: "sources.pullRequests.menu", route: "sources.pullRequests", permission: "Sources.PullRequests.Read" },
      // eolent:menu
    ],
    create: [
      // eolent:create
    ],
  };
}

export const sourcesMessages = {
  en: {
    ...pullRequestMessages.en,
    // eolent:messages-en
  },
  cs: {
    ...pullRequestMessages.cs,
    // eolent:messages-cs
  },
};
