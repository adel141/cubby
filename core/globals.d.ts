// What both the browser and Node give core/. Nothing else from either may be used here.
declare function structuredClone<T>(value: T): T;
declare const crypto: { randomUUID(): `${string}-${string}-${string}-${string}-${string}` };
declare const console: { error(...data: unknown[]): void };
