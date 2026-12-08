import 'package:material_ui/material_ui.dart';

import '../api.dart';
import '../theme.dart';
import '../widgets.dart';

class ApprovalsScreen extends StatelessWidget {
  const ApprovalsScreen({super.key, required this.api});
  final Api api;

  @override
  Widget build(BuildContext context) {
    return Loader<Map<String, dynamic>>(
      load: () async => await api.get('approvals') as Map<String, dynamic>,
      builder: (context, data, reload) {
        final documents = data['documents'] as List<dynamic>;
        final expenses = data['expenses'] as List<dynamic>;
        if (documents.isEmpty && expenses.isEmpty) {
          return const [Message(icon: Icons.task_alt, text: 'Không có chứng từ chờ bạn duyệt.')];
        }
        return [
          for (final d in documents)
            _ApprovalCard(
              key: ValueKey('doc-${d['id']}'),
              icon: Icons.description_outlined,
              title: '${d['type']} ${d['number']}',
              amount: d['amount'] as num,
              lines: [
                if ((d['summary'] as String?)?.isNotEmpty == true) (Icons.notes, d['summary'] as String),
                (
                  Icons.schedule,
                  'Gửi ngày ${date(d['requestedAt'] as String?)}${d['requestedBy'] == null ? '' : ' · ${d['requestedBy']}'}',
                ),
              ],
              decide: (approve, comment) => api.post('approvals/${d['id']}', {'approve': approve, 'comment': comment}),
              reload: reload,
            ),
          for (final c in expenses)
            _ApprovalCard(
              key: ValueKey('expense-${c['id']}'),
              icon: Icons.receipt_outlined,
              title: 'Chi phí ${c['number']}',
              amount: c['amount'] as num,
              lines: [
                (Icons.person_outline, '${c['employee']} · ${date(c['date'] as String?)}'),
                (Icons.notes, c['title'] as String),
                for (final l in c['lines'] as List<dynamic>) (Icons.chevron_right, '${l['description']}: ${money(l['amount'] as num)}'),
              ],
              decide: (approve, comment) => api.post('expenses/${c['id']}', {'approve': approve, 'comment': comment}),
              reload: reload,
            ),
        ];
      },
    );
  }
}

class _ApprovalCard extends StatefulWidget {
  const _ApprovalCard({
    super.key,
    required this.icon,
    required this.title,
    required this.amount,
    required this.lines,
    required this.decide,
    required this.reload,
  });
  final String title;
  final num amount;
  final IconData icon;
  final List<(IconData, String)> lines;
  final Future<dynamic> Function(bool approve, String? comment) decide;
  final Future<void> Function() reload;

  @override
  State<_ApprovalCard> createState() => _ApprovalCardState();
}

class _ApprovalCardState extends State<_ApprovalCard> {
  bool _busy = false;

  Future<void> _decide(bool approve) async {
    final comment = await showDialog<String>(
      context: context,
      builder: (_) => _DecisionDialog(title: widget.title, approve: approve),
    );
    if (comment == null || !mounted) return;
    setState(() => _busy = true);
    try {
      final result = await widget.decide(approve, comment.isEmpty ? null : comment);
      if (!mounted) return;
      toast(context, (result as Map)['message'] as String);
      await widget.reload();
    } on ApiException catch (e) {
      if (mounted) toast(context, e.message, error: true);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    return SoftCard(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Row(
            children: [
              IconBadge(icon: widget.icon, color: AppColors.accent),
              const SizedBox(width: 12),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(widget.title, style: const TextStyle(fontSize: 15, fontWeight: FontWeight.w600)),
                    Text(
                      money(widget.amount),
                      style: const TextStyle(color: AppColors.accentDark, fontSize: 21, fontWeight: FontWeight.w700),
                    ),
                  ],
                ),
              ),
            ],
          ),
          const SizedBox(height: 4),
          for (final line in widget.lines) MetaLine(line.$1, line.$2),
          const SizedBox(height: 12),
          const Divider(height: 1, color: AppColors.border),
          const SizedBox(height: 12),
          Row(
            children: [
              Expanded(
                child: OutlinedButton(
                  style: OutlinedButton.styleFrom(foregroundColor: AppColors.danger),
                  onPressed: _busy ? null : () => _decide(false),
                  child: const Text('Từ chối'),
                ),
              ),
              const SizedBox(width: 10),
              Expanded(
                child: FilledButton(onPressed: _busy ? null : () => _decide(true), child: const Text('Duyệt')),
              ),
            ],
          ),
        ],
      ),
    );
  }
}

/// Xác nhận duyệt / từ chối; từ chối bắt buộc nhập lý do.
class _DecisionDialog extends StatefulWidget {
  const _DecisionDialog({required this.title, required this.approve});
  final String title;
  final bool approve;

  @override
  State<_DecisionDialog> createState() => _DecisionDialogState();
}

class _DecisionDialogState extends State<_DecisionDialog> {
  final _comment = TextEditingController();

  @override
  void dispose() {
    _comment.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    return AlertDialog(
      title: Text('${widget.approve ? 'Duyệt' : 'Từ chối'} ${widget.title}?'),
      content: TextField(
        controller: _comment,
        maxLength: 300,
        maxLines: 2,
        onChanged: (_) => setState(() {}),
        decoration: InputDecoration(labelText: widget.approve ? 'Ghi chú (không bắt buộc)' : 'Lý do từ chối'),
      ),
      actions: [
        TextButton(onPressed: () => Navigator.pop(context), child: const Text('Hủy')),
        FilledButton(
          onPressed: widget.approve || _comment.text.trim().isNotEmpty ? () => Navigator.pop(context, _comment.text.trim()) : null,
          child: const Text('Xác nhận'),
        ),
      ],
    );
  }
}
