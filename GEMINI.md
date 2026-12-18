---
description: Quy tắc cố định về thiết kế luồng UX ngắn nhất mà người dùng có thể tự đi đúng trên web.
---

# QUY TẮC CỐ ĐỊNH: THIẾT KẾ ĐƯỜNG NGẮN NHẤT MÀ NGƯỜI DÙNG CÓ THỂ TỰ ĐI ĐÚNG

Áp dụng bắt buộc khi thiết kế, sửa hoặc mở rộng bất kỳ luồng nào trên web.

## 1. Nguyên tắc định hướng theo tác vụ người dùng
- Bắt đầu từ công việc người dùng cần hoàn thành: **ai làm**, **bắt đầu ở đâu**, **cần đạt kết quả gì**.
- Ở mỗi bước, người dùng phải tự biết rõ: **mình đang ở đâu**, **nên bấm gì tiếp**, và **thao tác đã hoàn tất hay chưa**.

## 2. Tối giản đường đi trong ngữ cảnh hiện tại
- Đặt hành động chính ngay tại nơi người dùng cần, với **tên nút nói rõ kết quả**.
- Ưu tiên xử lý ngay trong ngữ cảnh hiện tại, tái sử dụng dữ liệu đã có và cho phép sửa nếu cần.
- Loại bỏ các bước tìm menu, chuyển trang, nhập lại hoặc xác nhận thừa nếu bước đó không giúp người dùng quyết định đúng hoặc tránh sai sót.
- Sau khi đăng nhập, đưa người dùng quay về đúng việc đang làm dở nếu tài khoản có quyền.

## 3. Ràng buộc an toàn & phản hồi trung thực (Không được vi phạm)
- **Không** giảm thao tác bằng cách giấu thông tin quan trọng, bỏ kiểm tra phân quyền, hoặc bỏ bước xem lại đối với:
  - Giao dịch liên quan đến **tiền / quỹ / thanh toán**.
  - **Thay đổi phân quyền / vai trò**.
  - Các **thao tác khó hoặc không thể hoàn tác**.
- Chỉ báo **thành công** khi hệ thống đã thực sự xác nhận lưu/xử lý xong.
- Khi có **lỗi**, phải nói rõ **việc đã được ghi nhận hay chưa** và **người dùng cần làm gì tiếp**.

## 4. Quy trình trình bày & kiểm chứng bắt buộc trước khi chốt thiết kế
- Trước khi chốt thiết kế hoặc triển khai thay đổi luồng, trình bày đủ 4 phần:
  1. **Luồng hiện tại**
  2. **Luồng đề xuất**
  3. **Bước bỏ hoặc giữ & lý do**
  4. **Cách kiểm chứng**
- Kiểm chứng bằng cách cho người **đúng vai trò** tự thao tác từ **điểm vào thực tế** (không chỉ nút).
- So sánh trước và sau theo 4 chỉ số: **tỷ lệ tự hoàn thành**, **thời gian**, **số thao tác**, và **số lỗi**.
- Chỉ gọi là **tối ưu** khi người dùng làm dễ hơn hoặc nhanh hơn mà **dữ liệu, phân quyền và các luồng liên quan vẫn đúng**.
- **Không** áp cứng một số lần bấm cố định cho mọi tác vụ.
