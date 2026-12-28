"use client";

import { type ReactNode, useEffect, useRef, useState } from "react";

/** Holds `children` and, once they are taken away, the height they had, so that nothing under them moves. */
export function KeptPlace({ waiting, className, children }: { waiting?: ReactNode; className?: string; children?: ReactNode }) {
  const place = useRef<HTMLDivElement>(null);
  const [height, setHeight] = useState<number>();
  const empty = !children;
  useEffect(() => {
    const element = place.current;
    if (empty || !element) return;
    const observer = new ResizeObserver(() => setHeight(element.getBoundingClientRect().height));
    observer.observe(element);
    return () => observer.disconnect();
  }, [empty]);
  return (
    <div ref={place} data-kept-place="" className={className} style={empty ? { minHeight: height } : undefined}>
      {empty ? waiting : children}
    </div>
  );
}
