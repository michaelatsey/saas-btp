import { EntryPage, entryMetadata } from "@/components/entry-page";

export const generateMetadata = () => entryMetadata("/mes-taches");

export default function TasksPage() {
  return <EntryPage path="/mes-taches" />;
}
