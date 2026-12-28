import { EntryPage, entryMetadata } from "@/components/entry-page";

export const generateMetadata = () => entryMetadata("/audits-et-inspections");

export default function AuditsPage() {
  return <EntryPage path="/audits-et-inspections" />;
}
