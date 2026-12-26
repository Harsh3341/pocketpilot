import { memo, useState } from 'react';
import ReactMarkdown from 'react-markdown';
import remarkGfm from 'remark-gfm';
import { Check, Copy } from 'lucide-react';
import { useRuntimeStore } from '../store/useRuntimeStore';

interface MarkdownMessageProps {
  content: string;
  cwd?: string;
}

interface MarkdownNode {
  type: string;
  value?: string;
  children?: MarkdownNode[];
}

function preserveSoftLineBreaks() {
  return (tree: MarkdownNode) => {
    const visit = (node: MarkdownNode) => {
      if (!node.children) return;

      node.children = node.children.flatMap((child) => {
        visit(child);
        if (child.type !== 'text' || !child.value?.includes('\n')) return [child];

        const lines = child.value.split(/\r?\n/);
        return lines.flatMap((line, index) =>
          index === lines.length - 1
            ? [{ ...child, value: line }]
            : [{ ...child, value: line }, { type: 'break' }],
        );
      });
    };

    visit(tree);
  };
}

function CodeBlock({
  className,
  children,
}: {
  className?: string;
  children: React.ReactNode;
}) {
  const [copied, setCopied] = useState(false);
  const text = String(children).replace(/\n$/, '');
  const lang = className?.replace(/^language-/, '') ?? '';

  const handleCopy = () => {
    void navigator.clipboard.writeText(text);
    setCopied(true);
    setTimeout(() => setCopied(false), 1500);
  };

  return (
    <div className="my-2 overflow-hidden rounded-lg border border-zinc-800 bg-zinc-950">
      <div className="flex items-center justify-between border-b border-zinc-800/80 bg-zinc-900/70 px-3 py-1 text-[10px] text-zinc-400">
        <span className="font-mono uppercase">{lang || 'code'}</span>
        <button
          type="button"
          onClick={handleCopy}
          className="inline-flex items-center gap-1 rounded px-1.5 py-0.5 text-zinc-400 hover:bg-zinc-800 hover:text-zinc-100"
        >
          {copied ? <Check className="h-3 w-3 text-emerald-400" /> : <Copy className="h-3 w-3" />}
          {copied ? 'Copied' : 'Copy'}
        </button>
      </div>
      <pre className="overflow-x-auto p-3 text-xs font-mono leading-relaxed text-zinc-200">
        <code>{text}</code>
      </pre>
    </div>
  );
}

export const MarkdownMessage = memo(function MarkdownMessage({ content, cwd }: MarkdownMessageProps) {
  const openWorkspaceFile = useRuntimeStore((state) => state.openWorkspaceFile);

  return (
    <div className="prose prose-invert max-w-none text-sm leading-relaxed text-zinc-200 space-y-2 break-words">
      <ReactMarkdown
        remarkPlugins={[remarkGfm, preserveSoftLineBreaks]}
        components={{
          p: ({ children }) => <p className="my-1.5 leading-relaxed">{children}</p>,
          ul: ({ children }) => <ul className="my-1.5 list-disc pl-5 space-y-0.5">{children}</ul>,
          ol: ({ children }) => <ol className="my-1.5 list-decimal pl-5 space-y-0.5">{children}</ol>,
          li: ({ children }) => <li className="leading-relaxed">{children}</li>,
          h1: ({ children }) => <h1 className="mt-3 mb-1.5 text-base font-semibold text-zinc-100">{children}</h1>,
          h2: ({ children }) => <h2 className="mt-3 mb-1 text-sm font-semibold text-zinc-100">{children}</h2>,
          h3: ({ children }) => <h3 className="mt-2 mb-1 text-xs font-semibold uppercase tracking-wide text-zinc-300">{children}</h3>,
          blockquote: ({ children }) => (
            <blockquote className="my-2 border-l-2 border-indigo-500/60 pl-3 text-zinc-400 italic">
              {children}
            </blockquote>
          ),
          table: ({ children }) => (
            <div className="my-2 overflow-x-auto rounded-lg border border-zinc-800">
              <table className="w-full border-collapse text-xs">{children}</table>
            </div>
          ),
          th: ({ children }) => (
            <th className="border-b border-zinc-800 bg-zinc-900/80 px-2.5 py-1.5 text-left font-semibold text-zinc-200">
              {children}
            </th>
          ),
          td: ({ children }) => (
            <td className="border-b border-zinc-800/60 px-2.5 py-1.5 text-zinc-300">{children}</td>
          ),
          a: ({ href, children }) => {
            const isLocalRelative =
              href &&
              !href.startsWith('http://') &&
              !href.startsWith('https://') &&
              !href.startsWith('mailto:') &&
              !href.startsWith('#');

            if (isLocalRelative && cwd) {
              const cleanPath = href.replace(/^file:\/\//, '').split('#')[0];
              return (
                <button
                  type="button"
                  onClick={() => void openWorkspaceFile(cwd, cleanPath)}
                  className="text-indigo-400 underline decoration-indigo-500/50 hover:text-indigo-300"
                >
                  {children}
                </button>
              );
            }

            return (
              <a
                href={href}
                target="_blank"
                rel="noreferrer"
                className="text-indigo-400 underline decoration-indigo-500/50 hover:text-indigo-300"
              >
                {children}
              </a>
            );
          },
          code: ({ className, children }) => {
            const isBlock = Boolean(className) || String(children).includes('\n');
            if (isBlock) {
              return <CodeBlock className={className}>{children}</CodeBlock>;
            }
            const raw = String(children);
            const looksLikeRepoFile =
              Boolean(cwd) &&
              !raw.includes(' ') &&
              (raw.includes('/') || raw.includes('\\')) &&
              /\.[a-z0-9]{1,6}$/i.test(raw);
            if (looksLikeRepoFile && cwd) {
              return (
                <button
                  type="button"
                  onClick={() => void openWorkspaceFile(cwd, raw.replace(/\\/g, '/'))}
                  title={`Open ${raw} in editor`}
                  className="rounded bg-zinc-800/90 px-1 py-0.5 font-mono text-xs text-indigo-300 hover:bg-indigo-500/20"
                >
                  {raw}
                </button>
              );
            }
            return (
              <code className="rounded bg-zinc-800/90 px-1 py-0.5 font-mono text-xs text-zinc-200">
                {children}
              </code>
            );
          },
        }}
      >
        {content}
      </ReactMarkdown>
    </div>
  );
});
