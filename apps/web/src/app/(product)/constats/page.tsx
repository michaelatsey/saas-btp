import { EntryPage, entryMetadata } from "@/components/entry-page";

export const generateMetadata = () => entryMetadata("/constats");

export default function FindingsPage() {
  return <EntryPage path="/constats" />;
}
