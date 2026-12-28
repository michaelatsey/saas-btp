import { EntryPage, entryMetadata } from "@/components/entry-page";

export const generateMetadata = () => entryMetadata("/rapports");

export default function ReportsPage() {
  return <EntryPage path="/rapports" />;
}
