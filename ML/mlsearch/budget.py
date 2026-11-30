"""Compute-unit budget guard."""


class BudgetExceeded(Exception):
    pass


def estimate_cu(seconds_for_sample, sample_fraction, cu_per_hour):
    return seconds_for_sample / sample_fraction / 3600 * cu_per_hour


def check(estimate, remaining):
    if estimate > remaining:
        raise BudgetExceeded(f"estimated {estimate:.2f} CU exceeds remaining budget {remaining:.2f} CU")
