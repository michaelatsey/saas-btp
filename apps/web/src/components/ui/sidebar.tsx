"use client"

import * as React from "react"
import { mergeProps } from "@base-ui/react/merge-props"
import { useRender } from "@base-ui/react/use-render"
import { cn } from "cn"

// The parts of shadcn's sidebar that a screen uses, brought to design/field-interface-rules.md: entries
// drawn 36px high that answer a finger over 48px, 8px apart (`touch`, rule 1), no text below 14px, an
// opaque focus, still under reduced motion. The menu never folds away on a wide screen, so shadcn's
// provider, its cookie, its shortcut and its tooltips are left out.

function SidebarHeader({ className, ...props }: React.ComponentProps<"div">) {
  return (
    <div
      data-slot="sidebar-header"
      className={cn("flex shrink-0 flex-col gap-4 p-4", className)}
      {...props}
    />
  )
}

function SidebarFooter({ className, ...props }: React.ComponentProps<"div">) {
  return (
    <div
      data-slot="sidebar-footer"
      className={cn("shrink-0 border-t border-divider p-4", className)}
      {...props}
    />
  )
}

function SidebarContent({ className, ...props }: React.ComponentProps<"div">) {
  return (
    <div
      data-slot="sidebar-content"
      className={cn(
        "flex min-h-0 flex-1 flex-col gap-4 overflow-y-auto px-2 py-2 touch:gap-6",
        className
      )}
      {...props}
    />
  )
}

function SidebarGroup({ className, ...props }: React.ComponentProps<"div">) {
  return (
    <div
      role="group"
      data-slot="sidebar-group"
      className={cn("flex flex-col gap-1 touch:gap-3", className)}
      {...props}
    />
  )
}

function SidebarGroupLabel({ className, ...props }: React.ComponentProps<"p">) {
  return (
    <p
      data-slot="sidebar-group-label"
      className={cn("px-2 py-1 text-sm text-muted-foreground", className)}
      {...props}
    />
  )
}

function SidebarMenu({ className, ...props }: React.ComponentProps<"ul">) {
  return (
    <ul
      data-slot="sidebar-menu"
      className={cn("flex flex-col gap-0.5 touch:gap-5", className)}
      {...props}
    />
  )
}

function SidebarMenuItem({ ...props }: React.ComponentProps<"li">) {
  return <li data-slot="sidebar-menu-item" {...props} />
}

function SidebarMenuButton({
  render,
  className,
  ...props
}: useRender.ComponentProps<"button">) {
  return useRender({
    defaultTagName: "button",
    props: mergeProps<"button">(
      {
        className: cn(
          "relative flex h-9 w-full items-center gap-2 rounded-md px-2 text-left text-sm outline-none select-none hover:bg-sidebar-accent hover:text-sidebar-accent-foreground focus-visible:ring-2 focus-visible:ring-sidebar-ring focus-visible:ring-inset aria-[current=page]:bg-sidebar-accent aria-[current=page]:font-medium aria-[current=page]:text-sidebar-accent-foreground touch:after:absolute touch:after:inset-x-0 touch:after:top-1/2 touch:after:h-12 touch:after:-translate-y-1/2 touch:after:content-[''] [&_svg]:size-4 [&_svg]:shrink-0",
          className
        ),
      },
      props
    ),
    render,
    state: { slot: "sidebar-menu-button" },
  })
}

export {
  SidebarContent,
  SidebarFooter,
  SidebarGroup,
  SidebarGroupLabel,
  SidebarHeader,
  SidebarMenu,
  SidebarMenuButton,
  SidebarMenuItem,
}
