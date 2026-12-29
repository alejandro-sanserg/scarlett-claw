"""python -m unittest discover -s scripts/claw"""
import unittest

import claw


def entry(name, value):
    return f'  <data name="{name}" xml:space="preserve">\n    <value>{value}</value>\n  </data>\n'


def file(*entries):
    return '<root>\n' + ''.join(entry(*e) for e in entries) + '</root>\n'


class Versions(unittest.TestCase):
    def test_our_numbers_lie_between_scarletts(self):
        self.assertEqual(claw.next_version('v0.2.10', []), '0.2.10')
        self.assertEqual(claw.next_version('v0.2.10', ['v0.2.10']), '0.2.10.1')
        self.assertEqual(claw.next_version('v0.2.9.2', []), '0.2.9.200')
        self.assertEqual(claw.next_version('v0.2.9.2', ['v0.2.9.200', 'v0.2.9.201']), '0.2.9.202')

    def test_only_finished_releases(self):
        def release(tag, pre=False, draft=False):
            return {'tag_name': tag, 'prerelease': pre, 'draft': draft}
        self.assertEqual(claw.newest_stable([release('v0.2.9'), release('v0.2.10'), release('v0.2.10.1', pre=True),
                                             release('v0.3.0', draft=True), release('themes')]), 'v0.2.10')
        self.assertIsNone(claw.newest_stable([]))


class Texts(unittest.TestCase):
    base = file(('A', 'one'), ('B', 'two'))

    def merge(self, ours, theirs):
        return claw.merge_texts(self.base, ours, theirs)

    def test_both_add_at_the_end(self):
        merged, clashes = self.merge(file(('A', 'one'), ('B', 'two'), ('Claw', 'c')), file(('A', 'one'), ('B', 'two'), ('New', 'n')))
        self.assertEqual((merged, clashes), (file(('A', 'one'), ('B', 'two'), ('New', 'n'), ('Claw', 'c')), []))

    def test_each_changes_another(self):
        self.assertEqual(self.merge(file(('A', 'ours'), ('B', 'two')), file(('A', 'one'), ('B', 'theirs'))),
                         (file(('A', 'ours'), ('B', 'theirs')), []))

    def test_both_change_the_same(self):
        merged, clashes = self.merge(file(('A', 'ours'), ('B', 'two')), file(('A', 'theirs'), ('B', 'two')))
        self.assertEqual(merged, file(('A', 'theirs'), ('B', 'two')))
        self.assertEqual([c[0] for c in clashes], ['A'])

    def test_a_text_scarlett_dropped_stays_away(self):
        self.assertEqual(self.merge(file(('A', 'ours'), ('B', 'two')), file(('B', 'two'))), (file(('B', 'two')), []))


class Hardware(unittest.TestCase):
    source = 'int Max = 35;\nvar s = $$"""\n  Check $x {{A.Max}}\n  """;\n'

    def test_a_rename_is_fine_a_number_or_a_line_of_the_script_is_not(self):
        same = claw.fixed_parts(self.source)
        self.assertEqual(claw.fixed_parts(self.source.replace('int Max', 'int Most').replace('A.Max', 'A.Most')), same)
        self.assertNotEqual(claw.fixed_parts(self.source.replace('35', '45')), same)
        self.assertNotEqual(claw.fixed_parts(self.source.replace('Check', '')), same)


if __name__ == '__main__':
    unittest.main()
