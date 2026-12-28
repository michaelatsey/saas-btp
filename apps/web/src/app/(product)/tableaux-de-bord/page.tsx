import { EntryPage, entryMetadata } from "@/components/entry-page";

export const generateMetadata = () => entryMetadata("/tableaux-de-bord");

export default function DashboardsPage() {
  return <EntryPage path="/tableaux-de-bord" />;
}
