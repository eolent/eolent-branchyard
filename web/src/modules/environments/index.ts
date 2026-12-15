// The frontend module of Environments: its routes, menu entries and texts.
import type { ComponentType } from "react";
import type { ModuleRegistration } from "@eolent/core";
import { EngineReportPage, EnvironmentsPage } from "./environments.tsx";
import { environmentMessages } from "./environments.messages.ts";

/** Register it with `registry.register(environmentsModule())` and `catalog.register("environments", environmentsMessages)` (src/modules/index.ts does). */
export function environmentsModule(): ModuleRegistration<ComponentType> {
  return {
    name: "Environments",
    routes: [
      { id: "environments.environments", path: "/environments", component: EnvironmentsPage, permission: "Environments.Environments.Read" },
      { id: "environments.environments.record", path: "/environments/:id", component: EnvironmentsPage, permission: "Environments.Environments.Read" },
      { id: "environments.engineReport", path: "/engine-report", component: EngineReportPage, permission: "Environments.EngineReport.Read" },
      // eolent:routes
    ],
    menu: [
      { id: "environments.menu.environments", label: "environments.menu", route: "environments.environments", permission: "Environments.Environments.Read" },
      { id: "environments.menu.engineReport", label: "environments.engineReport.menu", route: "environments.engineReport", permission: "Environments.EngineReport.Read" },
      // eolent:menu
    ],
    create: [
      { id: "environments.create.environment", label: "environments.create", route: "environments.environments", permission: "Environments.Environments.Create" },
      // eolent:create
    ],
  };
}

export const environmentsMessages = {
  en: {
    ...environmentMessages.en,
    // eolent:messages-en
  },
  cs: {
    ...environmentMessages.cs,
    // eolent:messages-cs
  },
};
