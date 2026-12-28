import { EntryPage, entryMetadata } from "@/components/entry-page";

export const generateMetadata = () => entryMetadata("/equipes");

export default function TeamsPage() {
  return <EntryPage path="/equipes" />;
}
