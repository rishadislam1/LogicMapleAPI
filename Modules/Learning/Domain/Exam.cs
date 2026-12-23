namespace LogicMaple.Modules.Learning.Domain;

public sealed record BankQuestion(string Prompt, string Kind, string[] Choices, string[] Key, string Explanation)
{
    public bool Correct(string[] response) => response.Length == Key.Length &&
        Key.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(response.Select(x => x.Trim()));
}

public sealed record ExamBank(BankQuestion[] Questions, int Draw, int Pass, int Limit, int Minutes, string Rubric)
{
    public void Validate()
    {
        static bool Invalid(string value) => string.IsNullOrWhiteSpace(value) || value.Length > 1000;
        if (Questions is not { Length: > 0 and <= 100 } || Draw < 1 || Draw > Questions.Length ||
           Pass is < 1 or > 100 || Limit is < 1 or > 10 || Minutes is < 1 or > 180 || Rubric is not { Length: <= 2000 })
            throw new ArgumentException("Check assessment settings.");
        foreach (var q in Questions)
            if (q == null || Invalid(q.Prompt) || Invalid(q.Explanation) || q.Kind is not ("single" or "multi" or "short") ||
               q.Choices is not { Length: <= 12 } || q.Choices.Any(Invalid) ||
               q.Choices.Distinct(StringComparer.OrdinalIgnoreCase).Count() != q.Choices.Length ||
               q.Key is not { Length: > 0 and <= 12 } || q.Key.Any(Invalid) ||
               q.Key.Distinct(StringComparer.OrdinalIgnoreCase).Count() != q.Key.Length ||
               q.Kind != "multi" && q.Key.Length != 1 ||
               (q.Kind == "short" ? q.Choices.Length != 0 : q.Choices.Length < 2 || q.Key.Except(q.Choices).Any()))
                throw new ArgumentException("Check questions and answers.");
    }

    public int Grade(int[] pool, string[][] answers)
    {
        if (answers == null || answers.Length != pool.Length || answers.Any(a => a is not { Length: <= 12 } || a.Any(x => x is not { Length: <= 1000 })))
            throw new ArgumentException("Invalid answers.");
        return 100 * pool.Where((n, i) => Questions[n].Correct(answers[i])).Count() / pool.Length;
    }
}
