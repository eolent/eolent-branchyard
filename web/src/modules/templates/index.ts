// The frontend module of Templates: its routes, menu entries and texts.
import type { ComponentType } from "react";
import type { ModuleRegistration } from "@eolent/core";
import { TemplatesPage } from "./templates.tsx";
import { templateMessages } from "./templates.messages.ts";

/** Register it with `registry.register(templatesModule())` and `catalog.register("templates", templatesMessages)` (src/modules/index.ts does). */
export function templatesModule(): ModuleRegistration<ComponentType> {
  return {
    name: "Templates",
    routes: [
      { id: "templates.templates", path: "/templates", component: TemplatesPage, permission: "Templates.Templates.Read" },
      { id: "templates.templates.record", path: "/templates/:id", component: TemplatesPage, permission: "Templates.Templates.Read" },
      // eolent:routes
    ],
    menu: [
      { id: "templates.menu.templates", label: "templates.menu", route: "templates.templates", permission: "Templates.Templates.Read" },
      // eolent:menu
    ],
    create: [
      { id: "templates.create.template", label: "templates.create", route: "templates.templates", permission: "Templates.Templates.Create" },
      // eolent:create
    ],
  };
}

export const templatesMessages = {
  en: {
    ...templateMessages.en,
    // eolent:messages-en
  },
  cs: {
    ...templateMessages.cs,
    // eolent:messages-cs
  },
};
