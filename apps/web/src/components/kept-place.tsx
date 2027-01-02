"use client";

import { type ReactNode, useEffect, useRef, useState } from "react";

/** Holds `children` and, once they are taken away, the height they had, so that nothing under them moves. `beside`: the width too, for what follows on the line. */
export function KeptPlace({ waiting, beside = false, className, children }: { waiting?: ReactNode; beside?: boolean; className?: string; children?: ReactNode }) {
  const place = useRef<HTMLDivElement>(null);
  const [size, setSize] = useState<{ width: number; height: number }>();
  const empty = !children;
  useEffect(() => {
    const element = place.current;
    if (empty || !element) return;
    const observer = new ResizeObserver(() => setSize(element.getBoundingClientRect()));
    observer.observe(element);
    return () => observer.disconnect();
  }, [empty]);
  return (
    <div ref={place} data-kept-place="" className={className} style={empty ? { minHeight: size?.height, minWidth: beside ? size?.width : undefined } : undefined}>
      {empty ? waiting : children}
    </div>
  );
}
