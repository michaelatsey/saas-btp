import { EntryPage, entryMetadata } from "@/components/entry-page";

export const generateMetadata = () => entryMetadata("/actions-correctives");

export default function CorrectiveActionsPage() {
  return <EntryPage path="/actions-correctives" />;
}
