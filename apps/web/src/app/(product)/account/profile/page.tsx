import { EntryPage, entryMetadata } from "@/components/entry-page";

export const generateMetadata = () => entryMetadata("/account/profile");

export default function ProfilePage() {
  return <EntryPage path="/account/profile" />;
}
