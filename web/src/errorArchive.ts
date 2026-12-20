export type Example = { title: string; language: 'cpp' | 'python'; code: string }
export type ErrorInfo = {
  code: string; verdict: string; name: string; short: string; summary: string
  causes: string[]; mistakes: string[]; examples: Example[]; checklist: string[]
}

// `verdict` matches the names the API uses in /api/progress/verdicts.
export const errors: ErrorInfo[] = [
  {
    code: 'wa', verdict: 'WrongAnswer', name: 'Wrong Answer', short: 'WA',
    summary: 'Your program finished normally, but its output is different from what the judge expected.',
    causes: [
      'An edge case you did not think of: n = 1, all values equal, an empty or maximal input, negative numbers.',
      'Integer overflow: a product or sum that does not fit in 32 bits.',
      'A misread statement: strict vs non-strict inequality, 0-based vs 1-based, "at least" vs "exactly".',
      'A greedy idea or formula that works on the samples but is not always true.',
      'State carried over between test cases because a variable or container was not reset.',
      'Output format: wrong separator, missing line, or too little floating-point precision.',
    ],
    mistakes: [
      'Testing only the sample input.',
      'Using int when a value can reach about 2 billion or more.',
      'Declaring arrays globally and forgetting to clear them for each test case.',
      'Comparing floating-point numbers with ==.',
    ],
    examples: [
      {
        title: 'Overflow in C++', language: 'cpp',
        code: `// Wrong: a * b overflows int before it is stored
int a = 1000000000, b = 3;
long long bad = a * b;

// Fixed: widen first
long long good = (long long)a * b;`,
      },
      {
        title: 'State not reset between test cases in Python', language: 'python',
        code: `seen = set()            # wrong: shared by every test case

def solve():
    n = int(input())
    ...

# Fixed: create the container inside the function
def solve():
    seen = set()
    n = int(input())
    ...`,
      },
    ],
    checklist: [
      'Re-read the statement and check every constraint and example.',
      'Try the smallest inputs (n = 1, 2) and the largest values.',
      'Check each sum and product for overflow; use 64-bit if unsure.',
      'Reset all containers and counters per test case.',
      'Write a slow, obviously correct solution and compare outputs on random small inputs.',
    ],
  },
  {
    code: 'tle', verdict: 'TimeLimit', name: 'Time Limit Exceeded', short: 'TLE',
    summary: 'Your program did not finish within the time limit. It may be too slow, or it may never stop.',
    causes: [
      'The algorithm is too slow for the constraints. Plain C++ handles roughly 10^8 simple operations per second, so O(n^2) fails for n = 200 000.',
      'Slow input and output: reading or printing hundreds of thousands of lines without fast I/O.',
      'The same work is repeated: no memoization, or a search that revisits states.',
      'An infinite loop, often a loop variable that is never updated or a wrong exit condition.',
      'Expensive operations inside a loop: erasing from the front of a vector, building strings with repeated concatenation.',
    ],
    mistakes: [
      'Not estimating the number of operations before coding.',
      'Using endl, which flushes the output every time.',
      'Calling input() in a loop for large inputs in Python.',
    ],
    examples: [
      {
        title: 'Fast I/O in C++', language: 'cpp',
        code: `int main() {
    ios::sync_with_stdio(false);
    cin.tie(nullptr);
    // use '\\n' instead of endl
    cout << answer << '\\n';
}`,
      },
      {
        title: 'Fast input in Python', language: 'python',
        code: `import sys
input = sys.stdin.readline   # much faster than the built-in input

n = int(input())
a = list(map(int, input().split()))`,
      },
    ],
    checklist: [
      'Write the complexity next to the constraints. Is it below about 10^8 to 10^9 operations?',
      'Enable fast I/O.',
      'Look for repeated work you can store (memoization, prefix sums, a set or map).',
      'Check every loop for a condition that really ends.',
      'Test with the largest possible input on your own machine.',
    ],
  },
  {
    code: 'rte', verdict: 'RuntimeError', name: 'Runtime Error', short: 'RTE',
    summary: 'Your program crashed or exited with an error while running.',
    causes: [
      'Reading outside an array or vector: an index of -1, or n when the size is n.',
      'Division or modulo by zero.',
      'Stack overflow from very deep recursion, for example a DFS over a long chain of 200 000 nodes.',
      'Python: IndexError, ValueError while parsing input, or RecursionError (the default depth limit is about 1000).',
      'An array declared smaller than the maximum input size.',
      'main finishes with a non-zero exit code.',
    ],
    mistakes: [
      'Sizing arrays exactly n instead of n + 1 or more.',
      'Recursing without a depth estimate.',
      'Not handling an empty input case when parsing.',
    ],
    examples: [
      {
        title: 'Array too small in C++', language: 'cpp',
        code: `// Wrong: n can be 200000, so index n is out of range
int a[100000];

// Fixed: read the limit from the statement and add a margin
const int N = 200000 + 5;
int a[N];`,
      },
      {
        title: 'Recursion depth in Python', language: 'python',
        code: `# Recursive DFS fails on a path of 10^5 nodes.
# Use an explicit stack instead:
stack = [start]
seen = [False] * (n + 1)
seen[start] = True
while stack:
    v = stack.pop()
    for u in graph[v]:
        if not seen[u]:
            seen[u] = True
            stack.append(u)`,
      },
    ],
    checklist: [
      'Compare every array size with the maximum in the constraints.',
      'Check each index and each divisor before using it.',
      'Estimate recursion depth; switch to a loop if it can reach about 10^5.',
      'In C++, compile with -fsanitize=address,undefined while testing.',
      'Return 0 from main.',
    ],
  },
  {
    code: 'mle', verdict: 'MemoryLimit', name: 'Memory Limit Exceeded', short: 'MLE',
    summary: 'Your program used more memory than the problem allows, usually 256 MB.',
    causes: [
      'A table that is too large: a 10 000 x 10 000 array of int is 400 MB.',
      'A dynamic programming table that keeps every row when only the previous row is needed.',
      'Storing all input or all intermediate states when a running value is enough.',
      'Python lists of numbers: each integer takes far more memory than in C++.',
      'Recursion or a queue that grows without bound.',
    ],
    mistakes: [
      'Not multiplying the number of elements by the size of each element.',
      'Using long long where int is enough.',
      'Keeping the whole input in memory.',
    ],
    examples: [
      {
        title: 'Rolling array in C++', language: 'cpp',
        code: `// dp[i][j] needs only dp[i-1][*]: keep two rows
vector<long long> prev(m + 1), cur(m + 1);
for (int i = 1; i <= n; i++) {
    for (int j = 1; j <= m; j++)
        cur[j] = prev[j] + cur[j - 1];
    swap(prev, cur);
}`,
      },
      {
        title: 'Compact storage in Python', language: 'python',
        code: `from array import array

# 10**7 values in about 40 MB instead of several hundred
a = array('i', bytes(4 * 10**7))`,
      },
    ],
    checklist: [
      'Memory estimate: number of elements x bytes per element. Compare it with the limit.',
      'Can the table be reduced to the last row or last few values?',
      'Use int instead of long long when the range allows.',
      'Free or stop storing data you no longer need.',
    ],
  },
  {
    code: 'ce', verdict: 'CompileError', name: 'Compilation Error', short: 'CE',
    summary: 'The judge could not build your program, so it never ran.',
    causes: [
      'Syntax mistakes: a missing semicolon, an unmatched bracket or parenthesis.',
      'A name that is not declared, or a missing #include (for example <vector> or <algorithm>).',
      'Using a feature that the judge language version does not support, such as newer C++ features on an older standard.',
      'Type mismatches, for example assigning a string to an int.',
      'Python: bad indentation or mixing tabs and spaces. Some judges report this as a compilation error, others as a runtime error.',
    ],
    mistakes: [
      'Submitting without compiling locally with the judge\'s flags.',
      'Relying on #include <bits/stdc++.h>, which works on GCC but not on every compiler.',
      'Copying code between languages or versions without checking.',
    ],
    examples: [
      {
        title: 'Missing include in C++', language: 'cpp',
        code: `// Error: 'vector' was not declared in this scope
int main() {
    std::vector<int> v(10);
}

// Fixed
#include <vector>
int main() {
    std::vector<int> v(10);
}`,
      },
      {
        title: 'Indentation in Python', language: 'python',
        code: `# IndentationError: the body of the loop is not indented
for i in range(3):
print(i)

# Fixed
for i in range(3):
    print(i)`,
      },
    ],
    checklist: [
      'Read the first error message from the judge; later ones are often consequences.',
      'Compile locally with the same language standard, for example g++ -std=c++17.',
      'Include every header you use.',
      'In Python, use spaces only.',
    ],
  },
]

export const byCode = Object.fromEntries(errors.map((e) => [e.code, e])) as Record<string, ErrorInfo>
