// Completion lists and starter code for the in-browser editor. Plain data, no editor imports.
export type Lang = 'cpp' | 'python' | 'java'

export const langLabel: Record<Lang, string> = { cpp: 'C++17', python: 'Python 3', java: 'Java (class Main)' }

export const templates: Record<Lang, string> = {
  cpp: `#include <bits/stdc++.h>
using namespace std;

int main() {
    ios::sync_with_stdio(false);
    cin.tie(nullptr);

    return 0;
}
`,
  python: `import sys
input = sys.stdin.readline

def main():
    pass

main()
`,
  java: `import java.util.*;
import java.io.*;

public class Main {
    public static void main(String[] args) throws IOException {
        BufferedReader br = new BufferedReader(new InputStreamReader(System.in));
        StringTokenizer st = new StringTokenizer(br.readLine());
    }
}
`,
}

export type Snippet = { label: string; detail: string; template: string }

export const words: Record<Lang, string[]> = {
  cpp: ['alignas', 'auto', 'bool', 'break', 'case', 'catch', 'char', 'class', 'const', 'constexpr', 'continue', 'default', 'delete', 'do', 'double', 'else', 'enum', 'false', 'float', 'for', 'if', 'inline', 'int', 'long', 'namespace', 'new', 'nullptr', 'operator', 'private', 'public', 'return', 'short', 'signed', 'sizeof', 'static', 'struct', 'switch', 'template', 'this', 'true', 'try', 'typedef', 'typename', 'unsigned', 'using', 'vector', 'virtual', 'void', 'while',
    'cin', 'cout', 'cerr', 'endl', 'string', 'pair', 'make_pair', 'tuple', 'array', 'bitset', 'map', 'unordered_map', 'multimap', 'set', 'unordered_set', 'multiset', 'queue', 'deque', 'stack', 'priority_queue', 'list',
    'sort', 'stable_sort', 'reverse', 'unique', 'lower_bound', 'upper_bound', 'binary_search', 'min', 'max', 'min_element', 'max_element', 'swap', 'accumulate', 'iota', 'fill', 'memset', 'abs', 'sqrt', 'pow', 'gcd', 'lcm', 'next_permutation', 'prev_permutation', 'count', 'find', 'push_back', 'pop_back', 'emplace_back', 'push', 'pop', 'front', 'back', 'top', 'begin', 'end', 'size', 'empty', 'clear', 'insert', 'erase', 'first', 'second', 'getline', 'to_string', 'stoi', 'stoll', 'INT_MAX', 'INT_MIN', 'LLONG_MAX', 'long long', 'unsigned long long', 'ios::sync_with_stdio', 'cin.tie', 'nullptr'],
  python: ['False', 'None', 'True', 'and', 'as', 'assert', 'break', 'class', 'continue', 'def', 'del', 'elif', 'else', 'except', 'finally', 'for', 'from', 'global', 'if', 'import', 'in', 'is', 'lambda', 'nonlocal', 'not', 'or', 'pass', 'raise', 'return', 'try', 'while', 'with', 'yield',
    'abs', 'all', 'any', 'bin', 'bool', 'chr', 'dict', 'divmod', 'enumerate', 'filter', 'float', 'input', 'int', 'len', 'list', 'map', 'max', 'min', 'open', 'ord', 'pow', 'print', 'range', 'reversed', 'round', 'set', 'sorted', 'str', 'sum', 'tuple', 'zip',
    'sys', 'sys.stdin.readline', 'sys.setrecursionlimit', 'math', 'math.gcd', 'math.sqrt', 'math.floor', 'math.ceil', 'collections', 'defaultdict', 'Counter', 'deque', 'heapq', 'heappush', 'heappop', 'bisect', 'bisect_left', 'bisect_right', 'itertools', 'permutations', 'combinations', 'functools', 'lru_cache', 'append', 'extend', 'pop', 'sort', 'split', 'strip', 'join', 'items', 'keys', 'values', 'get', 'add', 'remove', 'popleft', 'appendleft'],
  java: ['abstract', 'boolean', 'break', 'byte', 'case', 'catch', 'char', 'class', 'continue', 'default', 'do', 'double', 'else', 'enum', 'extends', 'false', 'final', 'finally', 'float', 'for', 'if', 'implements', 'import', 'instanceof', 'int', 'interface', 'long', 'new', 'null', 'package', 'private', 'protected', 'public', 'return', 'short', 'static', 'super', 'switch', 'this', 'throw', 'throws', 'true', 'try', 'void', 'while',
    'String', 'StringBuilder', 'Math', 'System', 'System.out.println', 'System.out.print', 'System.in', 'Scanner', 'BufferedReader', 'InputStreamReader', 'PrintWriter', 'StringTokenizer', 'ArrayList', 'LinkedList', 'HashMap', 'TreeMap', 'HashSet', 'TreeSet', 'ArrayDeque', 'PriorityQueue', 'Arrays', 'Collections', 'List', 'Map', 'Set', 'Queue', 'Deque', 'Integer', 'Long', 'Double', 'Character', 'Integer.parseInt', 'Long.parseLong', 'Integer.MAX_VALUE', 'Long.MAX_VALUE', 'Arrays.sort', 'Arrays.fill', 'Collections.sort', 'nextInt', 'nextLong', 'nextLine', 'hasNext', 'readLine', 'nextToken', 'length', 'size', 'add', 'get', 'put', 'containsKey', 'getOrDefault', 'IOException'],
}

export const snippets: Record<Lang, Snippet[]> = {
  cpp: [
    { label: 'for', detail: 'for loop', template: 'for (int ${i} = 0; ${i} < ${n}; ${i}++) {\n\t${}\n}' },
    { label: 'forr', detail: 'reverse for loop', template: 'for (int ${i} = ${n} - 1; ${i} >= 0; ${i}--) {\n\t${}\n}' },
    { label: 'fori', detail: 'range-for', template: 'for (auto &${x} : ${v}) {\n\t${}\n}' },
    { label: 'while', detail: 'while loop', template: 'while (${cond}) {\n\t${}\n}' },
    { label: 'vec', detail: 'read a vector', template: 'int ${n};\ncin >> ${n};\nvector<int> ${a}(${n});\nfor (auto &x : ${a}) cin >> x;' },
    { label: 'tc', detail: 'test cases loop', template: 'int t;\ncin >> t;\nwhile (t--) {\n\t${}\n}' },
    { label: 'll', detail: 'typedef long long', template: 'typedef long long ll;' },
    { label: 'struct', detail: 'struct', template: 'struct ${Name} {\n\t${}\n};' },
    { label: 'dfs', detail: 'graph dfs', template: 'vector<vector<int>> g;\nvector<bool> vis;\nvoid dfs(int u) {\n\tvis[u] = true;\n\tfor (int v : g[u]) if (!vis[v]) dfs(v);\n}' },
    { label: 'sortcmp', detail: 'sort with lambda', template: 'sort(${v}.begin(), ${v}.end(), [](const auto &a, const auto &b) {\n\treturn ${a < b};\n});' },
    { label: 'main', detail: 'main function', template: 'int main() {\n\tios::sync_with_stdio(false);\n\tcin.tie(nullptr);\n\t${}\n\treturn 0;\n}' },
  ],
  python: [
    { label: 'for', detail: 'for in range', template: 'for ${i} in range(${n}):\n    ${}' },
    { label: 'while', detail: 'while loop', template: 'while ${cond}:\n    ${}' },
    { label: 'def', detail: 'function', template: 'def ${name}(${args}):\n    ${}' },
    { label: 'readints', detail: 'read ints on one line', template: '${a} = list(map(int, input().split()))' },
    { label: 'readn', detail: 'read n and a list', template: 'n = int(input())\na = list(map(int, input().split()))' },
    { label: 'tc', detail: 'test cases loop', template: 'for _ in range(int(input())):\n    ${}' },
    { label: 'ifmain', detail: 'main guard', template: 'if __name__ == "__main__":\n    main()' },
    { label: 'dd', detail: 'defaultdict', template: 'from collections import defaultdict\n${d} = defaultdict(int)' },
    { label: 'heap', detail: 'heapq', template: 'import heapq\n${h} = []\nheapq.heappush(${h}, ${x})' },
  ],
  java: [
    { label: 'fori', detail: 'for loop', template: 'for (int ${i} = 0; ${i} < ${n}; ${i}++) {\n\t${}\n}' },
    { label: 'while', detail: 'while loop', template: 'while (${cond}) {\n\t${}\n}' },
    { label: 'sout', detail: 'System.out.println', template: 'System.out.println(${});' },
    { label: 'scan', detail: 'Scanner', template: 'Scanner ${in} = new Scanner(System.in);\nint ${n} = ${in}.nextInt();' },
    { label: 'readarr', detail: 'read an int array', template: 'int ${n} = ${in}.nextInt();\nint[] ${a} = new int[${n}];\nfor (int i = 0; i < ${n}; i++) ${a}[i] = ${in}.nextInt();' },
    { label: 'main', detail: 'main method', template: 'public static void main(String[] args) throws IOException {\n\t${}\n}' },
    { label: 'sbuild', detail: 'StringBuilder', template: 'StringBuilder ${sb} = new StringBuilder();\n${sb}.append(${});\nSystem.out.print(${sb});' },
  ],
}

export type Mark = { line: number; col?: number; message: string; severity: 'error' | 'warning' }

// Turns compiler / interpreter text into line marks for the editor.
export function parseMarks(lang: Lang, text: string): Mark[] {
  const marks: Mark[] = []
  const seen = new Set<string>()
  const push = (line: number, col: number | undefined, message: string, severity: 'error' | 'warning') => {
    const key = `${line}:${message}`
    if (line < 1 || seen.has(key)) return
    seen.add(key)
    marks.push({ line, col, message: message.trim().slice(0, 300), severity })
  }
  for (const raw of text.split('\n')) {
    const row = raw.trim()
    let m: RegExpMatchArray | null
    if (lang === 'cpp') {
      if ((m = row.match(/^[\w./-]+:(\d+):(?:(\d+):)?\s*(fatal error|error|warning):\s*(.+)$/))) push(+m[1], m[2] ? +m[2] : undefined, m[4], m[3] === 'warning' ? 'warning' : 'error')
    } else if (lang === 'java') {
      if ((m = row.match(/^[\w./-]+\.java:(\d+):\s*(error|warning):\s*(.+)$/))) push(+m[1], undefined, m[3], m[2] === 'warning' ? 'warning' : 'error')
    } else {
      if ((m = row.match(/line (\d+)/i)) && /File "/.test(row)) push(+m[1], undefined, 'Error on this line (see the output below)', 'error')
    }
  }
  return marks
}
