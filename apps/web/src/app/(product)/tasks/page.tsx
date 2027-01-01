import { EntryPage, entryMetadata } from "@/components/entry-page";

export const generateMetadata = () => entryMetadata("/tasks");

export default function TasksPage() {
  return <EntryPage path="/tasks" />;
}
