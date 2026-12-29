import { ExamplePage, exampleMetadata } from "@/features/example/example-page";

type Props = PageProps<"/exemple/[company]/[[...page]]">;

export const generateMetadata = ({ params }: Props) => exampleMetadata(params);

export default function Page({ params }: Props) {
  return <ExamplePage params={params} />;
}
