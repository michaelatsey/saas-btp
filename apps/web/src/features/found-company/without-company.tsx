"use client";

import { usePathname } from "next/navigation";
import type { ReactNode } from "react";

import { companyIn } from "@/lib/company-address";

/**
 * For a person who enters no workspace: `children` says so, but at a company's address, whose page answers itself
 * (`./company-page.tsx`): the company is hidden, or theirs without a workspace.
 */
export function WithoutCompany({ companyPage, children }: { companyPage: ReactNode; children: ReactNode }) {
  return companyIn(usePathname()) === undefined ? children : companyPage;
}
