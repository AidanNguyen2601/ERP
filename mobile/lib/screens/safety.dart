import 'package:material_ui/material_ui.dart';

import '../api.dart';
import '../theme.dart';
import '../widgets.dart';

class SafetyScreen extends StatefulWidget {
  const SafetyScreen({super.key, required this.api});
  final Api api;

  @override
  State<SafetyScreen> createState() => _SafetyScreenState();
}

class _SafetyScreenState extends State<SafetyScreen> {
  int _version = 0;

  Future<void> _report() async {
    final message = await Navigator.push<String>(context, MaterialPageRoute(builder: (_) => ReportIncidentScreen(api: widget.api)));
    if (message == null || !mounted) return;
    toast(context, message);
    setState(() => _version++);
  }

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      floatingActionButton: widget.api.me!.can('safetyReport')
          ? FloatingActionButton.extended(onPressed: _report, icon: const Icon(Icons.add_alert), label: const Text('Báo sự cố'))
          : null,
      body: Loader<List<dynamic>>(
        key: ValueKey(_version),
        load: () async => await widget.api.get('safety') as List<dynamic>,
        builder: (context, list, _) {
          if (list.isEmpty) return const [Message(icon: Icons.health_and_safety_outlined, text: 'Chưa có sự cố nào được ghi.')];
          return [for (final i in list) _incident(i as Map<String, dynamic>), const SizedBox(height: 72)];
        },
      ),
    );
  }

  Widget _incident(Map<String, dynamic> i) {
    final open = i['open'] == true;
    final color = open ? AppColors.warning : AppColors.success;
    return SoftCard(
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          IconBadge(icon: open ? Icons.warning_amber_rounded : Icons.check_circle_outline, color: color),
          const SizedBox(width: 12),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(i['location'] as String, style: const TextStyle(fontSize: 15, fontWeight: FontWeight.w600)),
                const SizedBox(height: 4),
                Text(i['description'] as String, style: const TextStyle(height: 1.35)),
                MetaLine(Icons.event_outlined, '${date(i['date'] as String?)} · ${i['kind']} · ${i['severity']}'),
                const SizedBox(height: 8),
                Pill(open ? 'Đang xử lý' : 'Đã đóng', color: color),
              ],
            ),
          ),
        ],
      ),
    );
  }
}

class ReportIncidentScreen extends StatefulWidget {
  const ReportIncidentScreen({super.key, required this.api});
  final Api api;

  @override
  State<ReportIncidentScreen> createState() => _ReportIncidentScreenState();
}

class _ReportIncidentScreenState extends State<ReportIncidentScreen> {
  // Mã số khớp enum IncidentKind / IncidentSeverity của máy chủ.
  static const _kinds = {1: 'Suýt xảy ra', 2: 'Sơ cứu tại chỗ', 3: 'Tai nạn nghỉ việc', 4: 'Cháy nổ', 5: 'Hư hỏng tài sản', 9: 'Khác'};
  static const _severities = {1: 'Nhẹ', 2: 'Trung bình', 3: 'Nghiêm trọng', 4: 'Chết người'};

  final _form = GlobalKey<FormState>();
  final _location = TextEditingController();
  final _description = TextEditingController();
  final _lostDays = TextEditingController();
  int _kind = 1;
  int _severity = 1;
  DateTime _date = DateUtils.dateOnly(DateTime.now());
  bool _busy = false;

  @override
  void dispose() {
    _location.dispose();
    _description.dispose();
    _lostDays.dispose();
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
      final result = await widget.api.post('safety', {
        'date': _date.toIso8601String().substring(0, 10),
        'kind': _kind,
        'severity': _severity,
        'location': _location.text,
        'description': _description.text,
        'lostDays': int.tryParse(_lostDays.text) ?? 0,
      }) as Map;
      if (mounted) Navigator.pop(context, result['message'] as String);
    } on ApiException catch (e) {
      if (!mounted) return;
      setState(() => _busy = false);
      toast(context, e.message, error: true);
    }
  }

  String? _required(String? v) => v == null || v.trim().isEmpty ? 'Bắt buộc nhập' : null;

  InputDecoration _label(String text) => InputDecoration(labelText: text);

  @override
  Widget build(BuildContext context) {
    const gap = SizedBox(height: 12);
    return Scaffold(
      appBar: AppBar(title: const Text('Báo sự cố')),
      body: Form(
        key: _form,
        child: SingleChildScrollView(
          padding: const EdgeInsets.all(16),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              ListTile(
                contentPadding: EdgeInsets.zero,
                leading: const Icon(Icons.calendar_month),
                title: Text('Ngày xảy ra: ${date(_date.toIso8601String())}'),
                onTap: _pickDate,
              ),
              DropdownButtonFormField<int>(
                initialValue: _kind,
                decoration: _label('Loại sự cố'),
                items: [for (final e in _kinds.entries) DropdownMenuItem(value: e.key, child: Text(e.value))],
                onChanged: (v) => setState(() => _kind = v!),
              ),
              gap,
              DropdownButtonFormField<int>(
                initialValue: _severity,
                decoration: _label('Mức độ'),
                items: [for (final e in _severities.entries) DropdownMenuItem(value: e.key, child: Text(e.value))],
                onChanged: (v) => setState(() => _severity = v!),
              ),
              if (_kind == 3) ...[
                gap,
                TextFormField(
                  controller: _lostDays,
                  keyboardType: TextInputType.number,
                  validator: (v) => (int.tryParse(v ?? '') ?? 0) > 0 ? null : 'Nhập số ngày nghỉ',
                  decoration: _label('Số ngày nghỉ việc'),
                ),
              ],
              gap,
              TextFormField(controller: _location, maxLength: 150, validator: _required, decoration: _label('Địa điểm')),
              gap,
              TextFormField(
                controller: _description,
                maxLength: 1000,
                maxLines: 4,
                validator: _required,
                decoration: _label('Mô tả sự cố'),
              ),
              gap,
              FilledButton(onPressed: _busy ? null : _send, child: const Text('Gửi báo cáo')),
            ],
          ),
        ),
      ),
    );
  }
}
