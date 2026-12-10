import 'package:material_ui/material_ui.dart';

import '../api.dart';
import '../theme.dart';
import '../widgets.dart';

String _hours(num h) => h == h.roundToDouble() ? '${h.round()} giờ' : '${h.toString().replaceAll('.', ',')} giờ';

class TimesheetScreen extends StatefulWidget {
  const TimesheetScreen({super.key, required this.api});
  final Api api;

  @override
  State<TimesheetScreen> createState() => _TimesheetScreenState();
}

class _TimesheetScreenState extends State<TimesheetScreen> {
  int _version = 0;

  Future<void> _log() async {
    final message = await Navigator.push<String>(context, MaterialPageRoute(builder: (_) => LogTimeScreen(api: widget.api)));
    if (message == null || !mounted) return;
    toast(context, message);
    setState(() => _version++);
  }

  Future<void> _decide(int id, bool approve, Future<void> Function() reload) async {
    try {
      final r = await widget.api.post('timesheet/$id/${approve ? 'approve' : 'reject'}') as Map;
      if (!mounted) return;
      toast(context, r['message'] as String);
      await reload();
    } on ApiException catch (e) {
      if (mounted) toast(context, e.message, error: true);
    }
  }

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      floatingActionButton: FloatingActionButton.extended(onPressed: _log, icon: const Icon(Icons.more_time), label: const Text('Ghi giờ')),
      body: Loader<Map<String, dynamic>>(
        key: ValueKey(_version),
        load: () async => await widget.api.get('timesheet') as Map<String, dynamic>,
        builder: (context, data, reload) {
          final pending = data['pending'] as List<dynamic>;
          final recent = data['recent'] as List<dynamic>;
          return [
            if (pending.isNotEmpty) ...[
              SectionTitle('CHỜ DUYỆT (${pending.length})'),
              for (final t in pending) _entry(t as Map<String, dynamic>, onDecide: (a) => _decide(t['id'] as int, a, reload)),
            ],
            const SectionTitle('GẦN ĐÂY'),
            if (recent.isEmpty) const Message(icon: Icons.timer_outlined, text: 'Chưa có giờ công nào.'),
            for (final t in recent) _entry(t as Map<String, dynamic>),
            const SizedBox(height: 72),
          ];
        },
      ),
    );
  }

  Widget _entry(Map<String, dynamic> t, {void Function(bool approve)? onDecide}) {
    final pending = t['pending'] == true;
    final color = pending ? AppColors.warning : AppColors.success;
    return SoftCard(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              IconBadge(icon: Icons.timer_outlined, color: color),
              const SizedBox(width: 12),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text('${t['project']} · ${_hours(t['hours'] as num)}', style: const TextStyle(fontSize: 15, fontWeight: FontWeight.w600)),
                    const SizedBox(height: 4),
                    Text(t['description'] as String, style: const TextStyle(height: 1.35)),
                    MetaLine(Icons.person_outline, '${t['employee']} · ${date(t['date'] as String?)}${t['billable'] == true ? '' : ' · không tính tiền'}'),
                    const SizedBox(height: 8),
                    Pill(t['status'] as String, color: color),
                  ],
                ),
              ),
            ],
          ),
          if (onDecide != null) ...[
            const SizedBox(height: 8),
            Row(
              children: [
                Expanded(child: OutlinedButton(onPressed: () => onDecide(false), child: const Text('Từ chối'))),
                const SizedBox(width: 10),
                Expanded(child: FilledButton(onPressed: () => onDecide(true), child: const Text('Duyệt'))),
              ],
            ),
          ],
        ],
      ),
    );
  }
}

class LogTimeScreen extends StatefulWidget {
  const LogTimeScreen({super.key, required this.api});
  final Api api;

  @override
  State<LogTimeScreen> createState() => _LogTimeScreenState();
}

class _LogTimeScreenState extends State<LogTimeScreen> {
  final _form = GlobalKey<FormState>();
  final _hoursCtl = TextEditingController(text: '8');
  final _description = TextEditingController();
  late final Future<Map<String, dynamic>> _future = widget.api.get('timesheet').then((v) => v as Map<String, dynamic>);
  int? _project;
  int? _employee;
  bool _billable = true;
  DateTime _date = DateUtils.dateOnly(DateTime.now());
  bool _busy = false;

  @override
  void dispose() {
    _hoursCtl.dispose();
    _description.dispose();
    super.dispose();
  }

  Future<void> _pickDate() async {
    final picked = await showDatePicker(context: context, initialDate: _date, firstDate: DateTime(2020), lastDate: DateTime.now());
    if (picked != null) setState(() => _date = picked);
  }

  Future<void> _send() async {
    if (!_form.currentState!.validate()) return;
    setState(() => _busy = true);
    try {
      final result = await widget.api.post('timesheet', {
        'projectId': _project,
        'employeeId': _employee,
        'date': _date.toIso8601String().substring(0, 10),
        'hours': double.parse(_hoursCtl.text.replaceAll(',', '.')),
        'description': _description.text,
        'billable': _billable,
      }) as Map;
      if (mounted) Navigator.pop(context, result['message'] as String);
    } on ApiException catch (e) {
      if (!mounted) return;
      setState(() => _busy = false);
      toast(context, e.message, error: true);
    }
  }

  String? _required(String? v) => v == null || v.trim().isEmpty ? 'Bắt buộc nhập' : null;

  @override
  Widget build(BuildContext context) {
    const gap = SizedBox(height: 12);
    return Scaffold(
      appBar: AppBar(title: const Text('Ghi giờ công')),
      body: FutureBuilder<Map<String, dynamic>>(
        future: _future,
        builder: (context, snap) {
          if (snap.connectionState != ConnectionState.done) return const Center(child: CircularProgressIndicator());
          if (snap.hasError) return Message(icon: Icons.cloud_off, text: '${snap.error}');
          final projects = (snap.data!['projects'] as List<dynamic>).cast<Map<String, dynamic>>();
          if (projects.isEmpty) return const Message(icon: Icons.work_off_outlined, text: 'Chưa có dự án đang thực hiện.');
          final members = _project == null
              ? <Map<String, dynamic>>[]
              : (projects.firstWhere((p) => p['id'] == _project)['members'] as List<dynamic>).cast<Map<String, dynamic>>();
          return Form(
            key: _form,
            child: SingleChildScrollView(
              padding: const EdgeInsets.all(16),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.stretch,
                children: [
                  DropdownButtonFormField<int>(
                    initialValue: _project,
                    isExpanded: true,
                    decoration: const InputDecoration(labelText: 'Dự án'),
                    validator: (v) => v == null ? 'Chọn dự án' : null,
                    items: [for (final p in projects) DropdownMenuItem(value: p['id'] as int, child: Text('${p['code']} – ${p['name']}', overflow: TextOverflow.ellipsis))],
                    onChanged: (v) => setState(() {
                      _project = v;
                      _employee = null;
                    }),
                  ),
                  gap,
                  DropdownButtonFormField<int>(
                    key: ValueKey(_project),
                    initialValue: _employee,
                    isExpanded: true,
                    decoration: const InputDecoration(labelText: 'Nhân viên'),
                    validator: (v) => v == null ? 'Chọn nhân viên' : null,
                    items: [for (final m in members) DropdownMenuItem(value: m['id'] as int, child: Text(m['name'] as String))],
                    onChanged: (v) => setState(() => _employee = v),
                  ),
                  ListTile(
                    contentPadding: EdgeInsets.zero,
                    leading: const Icon(Icons.calendar_month),
                    title: Text('Ngày: ${date(_date.toIso8601String())}'),
                    onTap: _pickDate,
                  ),
                  TextFormField(
                    controller: _hoursCtl,
                    keyboardType: const TextInputType.numberWithOptions(decimal: true),
                    validator: (v) {
                      final h = double.tryParse((v ?? '').replaceAll(',', '.'));
                      return h == null || h < 0.25 || h > 24 ? 'Từ 0,25 đến 24 giờ' : null;
                    },
                    decoration: const InputDecoration(labelText: 'Số giờ'),
                  ),
                  gap,
                  TextFormField(controller: _description, maxLength: 300, maxLines: 3, validator: _required, decoration: const InputDecoration(labelText: 'Công việc đã làm')),
                  SwitchListTile(contentPadding: EdgeInsets.zero, title: const Text('Tính tiền khách'), value: _billable, onChanged: (v) => setState(() => _billable = v)),
                  gap,
                  FilledButton(onPressed: _busy ? null : _send, child: const Text('Ghi giờ')),
                ],
              ),
            ),
          );
        },
      ),
    );
  }
}
